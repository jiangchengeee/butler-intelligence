using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Butler.Core.Abstractions;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services.Vpn;

public sealed record ClashStatus(string Group, string? Node, string? Mode);

/// <summary>Clash / FlClash / Clash Verge 的本地 external-controller 客户端。</summary>
public sealed class ClashVpnController : IVpnController, IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly string _group;
    private readonly IAppLog? _log;

    public ClashVpnController(
        HttpClient http,
        string group = "PROXY",
        IAppLog? log = null,
        string displayName = "Clash")
    {
        _http = http;
        _group = string.IsNullOrWhiteSpace(group) ? "PROXY" : group;
        _log = log;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? "Clash" : displayName;
    }

    public string DisplayName { get; }

    public static HttpClient CreateHttpClient(
        string baseUrl,
        string? secret = null,
        HttpMessageHandler? handler = null)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        http.Timeout = TimeSpan.FromSeconds(5);

        if (!string.IsNullOrWhiteSpace(secret))
            http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", secret);

        return http;
    }

    public async Task<IReadOnlyList<string>> ListNodesAsync(CancellationToken ct = default)
    {
        var proxies = await GetProxiesAsync(ct);
        if (proxies is null)
            return Array.Empty<string>();

        var group = FindGroup(proxies);
        if (group?.Proxy.All is null)
            return Array.Empty<string>();

        return group.Proxy.All
            .Where(IsSelectableNode)
            .ToList();
    }

    public async Task SelectNodeAsync(string group, string node, CancellationToken ct = default)
    {
        var target = string.IsNullOrWhiteSpace(group) ? _group : group;
        using var response = await PutNodeAsync(target, node, ct);
        if (response.IsSuccessStatusCode)
        {
            _log?.Info($"VPN 节点已切换：{target} -> {node}");
            return;
        }

        // 配置里的组名（如 PROXY）在 FlClash 里可能不存在，回退到实际找到的组（如 GLOBAL）。
        var proxies = await GetProxiesAsync(ct);
        var actual = proxies is null ? null : FindGroup(proxies)?.Name;
        if (actual is not null && !string.Equals(actual, target, StringComparison.OrdinalIgnoreCase))
        {
            using var retry = await PutNodeAsync(actual, node, ct);
            retry.EnsureSuccessStatusCode();
            _log?.Info($"VPN 节点已切换：{actual} -> {node}");
            return;
        }

        response.EnsureSuccessStatusCode();
    }

    private Task<HttpResponseMessage> PutNodeAsync(string group, string node, CancellationToken ct) =>
        _http.PutAsJsonAsync(
            $"proxies/{Uri.EscapeDataString(group)}",
            new { name = node },
            Json,
            ct);

    public async Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        using var response = await _http.PatchAsJsonAsync(
            "configs",
            new { mode = enabled ? "rule" : "direct" },
            Json,
            ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<ClashStatus?> GetStatusAsync(CancellationToken ct = default)
    {
        var proxies = await GetProxiesAsync(ct);
        var group = proxies is null ? null : FindGroup(proxies);

        string? mode = null;
        try
        {
            using var response = await _http.GetAsync("configs", ct);
            if (response.IsSuccessStatusCode)
            {
                var config = await response.Content.ReadFromJsonAsync<ConfigsResponse>(Json, ct);
                mode = config?.Mode;
            }
        }
        catch
        {
            // 状态读取失败不影响节点列表。
        }

        return group is null
            ? null
            : new ClashStatus(group.Name, group.Proxy.Now, mode);
    }

    /// <summary>并发测延迟，选最低延迟的节点；全部失败返回 null。</summary>
    public async Task<string?> SelectFastestNodeAsync(
        string? group = null,
        CancellationToken ct = default)
    {
        var proxies = await GetProxiesAsync(ct);
        var target = proxies is null ? null : FindGroup(proxies);
        if (target?.Proxy.All is null)
            return null;

        var nodes = target.Proxy.All.Where(IsSelectableNode).Take(16).ToList();
        if (nodes.Count == 0)
            return null;

        var measurements = await Task.WhenAll(nodes.Select(async node =>
        {
            try
            {
                var delay = await GetDelayAsync(node, ct);
                return (Node: node, Delay: delay);
            }
            catch
            {
                return (Node: node, Delay: int.MaxValue);
            }
        }));

        var best = measurements
            .Where(m => m.Delay < int.MaxValue)
            .OrderBy(m => m.Delay)
            .FirstOrDefault();

        if (best.Node is null)
            return null;

        var groupName = target.Name;
        if (!string.IsNullOrWhiteSpace(group)
            && proxies is not null
            && proxies.TryGetValue(group, out var requested)
            && requested.All is { Count: > 1 })
            groupName = group;

        await SelectNodeAsync(groupName, best.Node, ct);
        _log?.Info($"VPN 已选择最低延迟节点：{best.Node} ({best.Delay} ms)");
        return best.Node;
    }

    private async Task<int> GetDelayAsync(string node, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            $"proxies/{Uri.EscapeDataString(node)}/delay" +
            "?timeout=3000&url=http%3A%2F%2Fwww.gstatic.com%2Fgenerate_204",
            ct);
        response.EnsureSuccessStatusCode();
        var delay = await response.Content.ReadFromJsonAsync<DelayResponse>(Json, ct);
        return delay?.Delay ?? int.MaxValue;
    }

    private async Task<Dictionary<string, ClashProxy>?> GetProxiesAsync(CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync("proxies", ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var data = await response.Content.ReadFromJsonAsync<ProxiesResponse>(Json, ct);
            return data?.Proxies;
        }
        catch (Exception ex)
        {
            _log?.Warn($"读取 Clash 节点失败：{ex.Message}");
            return null;
        }
    }

    private GroupInfo? FindGroup(Dictionary<string, ClashProxy> proxies)
    {
        if (proxies.TryGetValue(_group, out var configured) && configured.All is { Count: > 1 })
            return new GroupInfo(_group, configured);

        var preferred = new[] { "PROXY", "Proxy", "代理", "节点选择", "GLOBAL" };
        foreach (var name in preferred)
        {
            if (proxies.TryGetValue(name, out var proxy) && proxy.All is { Count: > 1 })
                return new GroupInfo(name, proxy);
        }

        return proxies
            .Where(kv => kv.Value.All is { Count: > 1 })
            .OrderByDescending(kv => kv.Value.All!.Count)
            .Select(kv => new GroupInfo(kv.Key, kv.Value))
            .FirstOrDefault();
    }

    private sealed record GroupInfo(string Name, ClashProxy Proxy);

    public void Dispose() => _http.Dispose();

    private static bool IsSelectableNode(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && !name.Equals("DIRECT", StringComparison.OrdinalIgnoreCase)
        && !name.Equals("REJECT", StringComparison.OrdinalIgnoreCase)
        && !name.Equals("GLOBAL", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("DIRECT", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("REJECT", StringComparison.OrdinalIgnoreCase);

    private sealed record ProxiesResponse(Dictionary<string, ClashProxy>? Proxies);

    private sealed record ClashProxy(string? Name, string? Type, string? Now, List<string>? All);

    private sealed record DelayResponse(int Delay);

    private sealed record ConfigsResponse(string? Mode);
}
