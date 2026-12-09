using System.Net.Http;
using Butler.Core.Abstractions;
using Butler.Core.Vpn;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services.Vpn;

/// <summary>优先探测用户在设置里指定的控制地址，不依赖进程名。</summary>
public sealed class ConfiguredVpnDetector : IVpnDetector
{
    private readonly Func<Butler.Windows.Models.AppSettings> _settings;
    private readonly IAppLog _log;

    public ConfiguredVpnDetector(
        Func<Butler.Windows.Models.AppSettings> settings,
        IAppLog log)
    {
        _settings = settings;
        _log = log;
    }

    public async Task<IVpnController?> DetectAsync(CancellationToken ct = default)
    {
        var settings = _settings();
        if (!settings.VpnAutoDetect || string.IsNullOrWhiteSpace(settings.VpnControllerUrl))
            return null;

        try
        {
            using var probe = ClashVpnController.CreateHttpClient(
                settings.VpnControllerUrl, settings.VpnSecret);
            probe.Timeout = TimeSpan.FromMilliseconds(800);
            using var response = await probe.GetAsync("version", ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var client = ClashVpnController.CreateHttpClient(
                settings.VpnControllerUrl, settings.VpnSecret);
            _log.Info($"已连接配置的 Clash 控制地址：{settings.VpnControllerUrl}");
            return new ClashVpnController(client, settings.VpnGroup, _log);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>通过“进程名 + 本地控制端口”识别 Clash 系客户端。</summary>
public sealed class ClashVpnDetector : IVpnDetector
{
    private static readonly HashSet<string> ProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "flclash", "clash verge", "clash-verge", "clash verge rev", "clash-verge-rev",
        "clash", "clash-win64", "mihomo", "verge-mihomo", "clashmeta", "clash-meta"
    };

    private readonly IProcessInventory _processes;
    private readonly string _secret;
    private readonly string _group;
    private readonly IAppLog _log;
    private readonly int[] _ports;

    public ClashVpnDetector(
        IProcessInventory processes,
        string secret,
        string group,
        IAppLog log,
        int[]? ports = null)
    {
        _processes = processes;
        _secret = secret;
        _group = group;
        _log = log;
        _ports = ports ?? new[] { 9090, 9097, 9091, 6170, 9099 };
    }

    public async Task<IVpnController?> DetectAsync(CancellationToken ct = default)
    {
        var running = _processes.GetProcesses()
            .Select(p => ForegroundAppClassifier.Normalize(p.Name))
            .Any(ProcessNames.Contains);

        if (!running)
            return null;

        foreach (var port in _ports)
        {
            var url = $"http://127.0.0.1:{port}";
            try
            {
                using var http = ClashVpnController.CreateHttpClient(url, _secret);
                http.Timeout = TimeSpan.FromMilliseconds(800);
                using var response = await http.GetAsync("version", ct);
                if (!response.IsSuccessStatusCode)
                    continue;

                _log.Info($"识别到 Clash 控制端口：{url}");
                var client = ClashVpnController.CreateHttpClient(url, _secret);
                return new ClashVpnController(client, _group, _log);
            }
            catch
            {
                // 该端口不是 Clash。
            }
        }

        return null;
    }
}

/// <summary>识别 v2rayN，并用系统代理开关做启停（节点列表不可用）。</summary>
public sealed class V2rayNVpnDetector : IVpnDetector
{
    private readonly IProcessInventory _processes;

    public V2rayNVpnDetector(IProcessInventory processes) => _processes = processes;

    public Task<IVpnController?> DetectAsync(CancellationToken ct = default)
    {
        var running = _processes.GetProcesses()
            .Select(p => ForegroundAppClassifier.Normalize(p.Name))
            .Any(name => name.Equals("v2rayn", StringComparison.OrdinalIgnoreCase));

        return Task.FromResult<IVpnController?>(
            running ? new SystemProxyVpnController() : null);
    }
}
