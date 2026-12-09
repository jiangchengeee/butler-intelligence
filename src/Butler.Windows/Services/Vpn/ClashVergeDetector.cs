using Butler.Core.Abstractions;
using Butler.Core.Vpn;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services.Vpn;

public sealed record ClashVergeConfig(string ControllerUrl, string? Secret, int MixedPort);

public static class ClashVergeConfigReader
{
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "io.github.clash-verge-rev.clash-verge-rev");

    public static string DefaultConfigPath => Path.Combine(DefaultDirectory, "clash-verge.yaml");

    public static ClashVergeConfig Read(string? path = null)
    {
        var file = path ?? DefaultConfigPath;
        var url = "http://127.0.0.1:9097";
        string? secret = null;
        var mixedPort = 7897;

        try
        {
            if (!File.Exists(file))
                return new ClashVergeConfig(url, null, mixedPort);

            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (line.StartsWith("external-controller:", StringComparison.OrdinalIgnoreCase))
                {
                    var value = Clean(line["external-controller:".Length..]);
                    if (value is not null)
                        url = Normalize(value);
                }
                else if (line.StartsWith("secret:", StringComparison.OrdinalIgnoreCase))
                {
                    secret = Clean(line["secret:".Length..]);
                }
                else if (line.StartsWith("mixed-port:", StringComparison.OrdinalIgnoreCase)
                         && int.TryParse(Clean(line["mixed-port:".Length..]), out var port)
                         && port > 0)
                {
                    mixedPort = port;
                }
            }
        }
        catch
        {
            // 配置读不到时用默认端口，探测失败再退回。
        }

        return new ClashVergeConfig(url, secret, mixedPort);
    }

    private static string Normalize(string controller)
    {
        var url = controller.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url;
        return url.TrimEnd('/');
    }

    private static string? Clean(string? value)
    {
        var cleaned = (value ?? string.Empty).Trim().Trim('"', '\'');
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }
}

/// <summary>识别 Clash Verge Rev：进程 + 其 external-controller，通过系统代理开关控制。</summary>
public sealed class ClashVergeVpnDetector : IVpnDetector
{
    private static readonly HashSet<string> ProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "clash-verge", "clash verge", "verge-mihomo", "clash-verge-service"
    };

    private readonly IProcessInventory _processes;
    private readonly IAppLog _log;
    private readonly string _group;
    private readonly Func<ClashVergeConfig?>? _configProvider;

    public ClashVergeVpnDetector(
        IProcessInventory processes,
        IAppLog log,
        string group,
        Func<ClashVergeConfig?>? configProvider = null)
    {
        _processes = processes;
        _log = log;
        _group = group;
        _configProvider = configProvider;
    }

    public async Task<IVpnController?> DetectAsync(CancellationToken ct = default)
    {
        var running = _processes.GetProcesses()
            .Select(p => ForegroundAppClassifier.Normalize(p.Name))
            .Any(ProcessNames.Contains);
        if (!running)
            return null;

        var config = _configProvider?.Invoke() ?? ClashVergeConfigReader.Read();
        if (config is null)
            return null;

        try
        {
            using var probe = ClashVpnController.CreateHttpClient(config.ControllerUrl, config.Secret);
            probe.Timeout = TimeSpan.FromMilliseconds(1000);
            using var response = await probe.GetAsync("version", ct);
            if (!response.IsSuccessStatusCode)
                return null;

            _log.Info($"识别到 Clash Verge：{config.ControllerUrl}（系统代理端口 {config.MixedPort}）");
            return new ClashVpnController(
                ClashVpnController.CreateHttpClient(config.ControllerUrl, config.Secret),
                _group,
                _log,
                "Clash Verge",
                manageSystemProxy: true,
                systemProxyPort: config.MixedPort,
                canAutoToggle: true);
        }
        catch (Exception ex)
        {
            _log.Warn($"Clash Verge 控制端口探测失败：{ex.Message}");
            return null;
        }
    }
}
