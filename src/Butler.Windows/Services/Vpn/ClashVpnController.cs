using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Butler.Core.Abstractions;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services.Vpn;

public sealed record ClashStatus(string Group, string? Node, string? Mode, bool? Tun = null);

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
    private readonly bool _manageTun;
    private readonly bool _manageSystemProxy;
    private readonly int _mixedPort;
    private readonly int _systemProxyPort;
    private readonly Action<bool, string> _setSystemProxy;

    public ClashVpnController(
        HttpClient http,
        string group = "PROXY",
        IAppLog? log = null,
        string displayName = "Clash",
        bool manageTun = false,
        int mixedPort = 7890,
        Action<bool, string>? systemProxySetter = null,
        bool manageSystemProxy = false,
        int systemProxyPort = 7897,
        bool canAutoToggle = true)
    {
        _http = http;
        _group = string.IsNullOrWhiteSpace(group) ? "PROXY" : group;
        _log = log;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? "Clash" : displayName;
        _manageTun = manageTun;
        _manageSystemProxy = manageSystemProxy;
        _mixedPort = mixedPort > 0 ? mixedPort : 7890;
        _systemProxyPort = systemProxyPort > 0 ? systemProxyPort : 7897;
        _setSystemProxy = systemProxySetter ?? SystemProxyState.SetEnabled;
        CanAutoToggle = canAutoToggle;
    }

    public string DisplayName { get; }

    /// <summary>FlClash 由 Butler 直接管理 TUN 开关；普通 Clash 只切 mode。</summary>
    public bool ManageTun => _manageTun;

    /// <summary>Clash Verge 通过系统代理开关控制，较 TUN 更稳定且不影响 Clash Verge 自己的 TUN 状态。</summary>
    public bool ManageSystemProxy => _manageSystemProxy;

    /// <summary>是否允许 Butler 自动开关（FlClash 的 UI 开关不受外部控制，设为 false）。</summary>
    public bool CanAutoToggle { get; }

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
        if (_manageSystemProxy)
        {
            _setSystemProxy(enabled, $"127.0.0.1:{_systemProxyPort}");
            return;
        }

        if (!_manageTun)
        {
            using var modeResponse = await _http.PatchAsJsonAsync(
                "configs",
                new { mode = enabled ? "rule" : "direct" },
                Json,
                ct);
            modeResponse.EnsureSuccessStatusCode();
            return;
        }

        // FlClash 的 external-controller 不控制 UI 上的 VPN 开关；
        // 直接改 TUN 开关，同时带上 mixed-port，避免 PATCH 把端口重置为 0。
        var payload = new Dictionary<string, object?>
        {
            ["tun"] = new Dictionary<string, object?>
            {
                ["enable"] = enabled,
                ["device"] = "FlClash",
                ["stack"] = "mixed",
                ["auto-route"] = true,
                ["auto-detect-interface"] = true,
                ["dns-hijack"] = new[] { "any:53" }
            },
            ["mixed-port"] = _mixedPort
        };

        using var response = await _http.PatchAsJsonAsync("configs", payload, Json, ct);
        response.EnsureSuccessStatusCode();

        // FlClash 走 TUN 时不要再叠加系统代理，两者同时开会导致 7890 端口连接被重置。
        _setSystemProxy(false, $"127.0.0.1:{_mixedPort}");
    }

    public async Task<ClashStatus?> GetStatusAsync(CancellationToken ct = default)
    {
        var proxies = await GetProxiesAsync(ct);
        var group = proxies is null ? null : FindGroup(proxies);

        string? mode = null;
        bool? tun = null;
        try
        {
            using var response = await _http.GetAsync("configs", ct);
            if (response.IsSuccessStatusCode)
            {
                var config = await response.Content.ReadFromJsonAsync<ConfigsResponse>(Json, ct);
                mode = config?.Mode;
                tun = config?.Tun?.Enable;
            }
        }
        catch
        {
            // 状态读取失败不影响节点列表。
        }

        return group is null
            ? null
            : new ClashStatus(group.Name, group.Proxy.Now, mode, tun);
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

        // 扫描组里的全部节点，不再只看前 16 个；并发限制 16，避免几百个节点打爆核心。
        var nodes = target.Proxy.All.Where(IsSelectableNode).ToList();
        if (nodes.Count == 0)
            return null;

        _log?.Info($"VPN 测速：扫描 {nodes.Count} 个节点");
        using var gate = new SemaphoreSlim(16);
        var measurements = await Task.WhenAll(nodes.Select(async node =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var delay = await GetNodeDelayAsync(node, ct);
                return (Node: node, Delay: delay);
            }
            catch
            {
                return (Node: node, Delay: int.MaxValue);
            }
            finally
            {
                gate.Release();
            }
        }));

        var best = measurements
            .Where(m => m.Delay < int.MaxValue)
            .OrderBy(m => m.Delay)
            .FirstOrDefault();

        if (best.Node is null)
        {
            _log?.Warn($"VPN 测速：{nodes.Count} 个节点都不可用");
            return null;
        }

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

    public async Task<bool> IsGroupAsync(string name, CancellationToken ct = default)
    {
        var proxies = await GetProxiesAsync(ct);
        return proxies is not null
               && proxies.TryGetValue(name, out var proxy)
               && proxy.All is { Count: > 0 };
    }

    public async Task<int> GetNodeDelayAsync(string node, CancellationToken ct)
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

    private static readonly string[] NonNodeMarkers =
    {
        "剩余流量", "套餐到期", "到期", "流量", "订阅", "官网", "客服", "重置", "过期",
        "Traffic", "Expire", "剩余",
        // 这些是 Clash 的策略组，不是可测速的实体节点。
        "自动选择", "故障转移", "负载均衡", "节点选择", "手动选择", "自动切换",
        "Fallback", "LoadBalance", "URLTest"
    };

    public static bool IsRealNode(string? name) =>
        !string.IsNullOrWhiteSpace(name) && IsSelectableNode(name);

    private static bool IsSelectableNode(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        if (name.Equals("DIRECT", StringComparison.OrdinalIgnoreCase)
            || name.Equals("REJECT", StringComparison.OrdinalIgnoreCase)
            || name.Equals("GLOBAL", StringComparison.OrdinalIgnoreCase)
            || name.Contains("DIRECT", StringComparison.OrdinalIgnoreCase)
            || name.Contains("REJECT", StringComparison.OrdinalIgnoreCase))
            return false;

        // 订阅里的“剩余流量 / 套餐到期”是信息条目，不是节点，绝不能切过去。
        return !NonNodeMarkers.Any(marker =>
            name.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>当前前台程序是否有走代理的活跃连接（用于判断“正在访问外网”）。</summary>
    public async Task<bool> HasActiveProxiedConnectionAsync(string? foregroundProcess, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync("connections", ct);
            if (!response.IsSuccessStatusCode)
                return false;

            var data = await response.Content.ReadFromJsonAsync<ConnectionsResponse>(Json, ct);
            if (data?.Connections is null || data.Connections.Count == 0)
                return false;

            var fg = NormalizeProcess(foregroundProcess);
            var fgIsDevHost = IsDevHost(fg);

            foreach (var connection in data.Connections)
            {
                var chains = connection.Chains;
                if (chains is null || chains.Count == 0)
                    continue;
                if (chains.Any(c => c.Equals("DIRECT", StringComparison.OrdinalIgnoreCase)
                                    || c.StartsWith("REJECT", StringComparison.OrdinalIgnoreCase)))
                    continue;

                var host = connection.Metadata?.Host;
                if (string.IsNullOrWhiteSpace(host))
                    continue;

                var process = NormalizeProcess(connection.Metadata?.Process);
                if (process.Length == 0)
                    continue;

                if (fg.Length > 0 && fg == process)
                    return true;

                // 终端/IDE 前台时，脚本/子进程（node/python/codex 等）的连接也算。
                if (fgIsDevHost && IsDevHost(process))
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static readonly HashSet<string> DevHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "windowsterminal", "wt", "cmd", "powershell", "pwsh", "code", "code - insiders",
        "devenv", "idea64", "pycharm64", "rider64", "webstorm64", "goland64", "node",
        "nodejs", "python", "pythonw", "java", "javaw", "go", "cargo", "dotnet", "butler"
    };

    private static bool IsDevHost(string process) =>
        process.Length > 0 && DevHosts.Contains(process);

    private static string NormalizeProcess(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        var trimmed = name.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        var slash = trimmed.LastIndexOf('\\');
        if (slash >= 0)
            trimmed = trimmed[(slash + 1)..];
        return trimmed.ToLowerInvariant();
    }

    private sealed record ConnectionsResponse(List<ConnectionEntry>? Connections);

    private sealed record ConnectionEntry(List<string>? Chains, ConnectionMetadata? Metadata);

    private sealed record ConnectionMetadata(string? Host, string? Process);

    private sealed record ProxiesResponse(Dictionary<string, ClashProxy>? Proxies);

    private sealed record ClashProxy(string? Name, string? Type, string? Now, List<string>? All);

    private sealed record DelayResponse(int Delay);

    private sealed record ConfigsResponse(string? Mode, TunConfig? Tun);

    private sealed record TunConfig(bool? Enable);
}
