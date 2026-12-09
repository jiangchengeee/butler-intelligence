using Butler.Core.Abstractions;
using Butler.Core.Vpn;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services.Vpn;

public sealed record FlClashRuntimeStatus(bool Enabled, string Mode, string Message);

/// <summary>
/// FlClash 没有开启 external-controller 时的只读/半控制适配器：
/// 能识别运行状态、系统代理、TUN，并可通过系统代理开关启停；
/// 但节点列表和切换必须由 FlClash 自己的 UI 完成。
/// </summary>
public sealed class FlClashVpnController : IVpnController
{
    private readonly FlClashConfig _config;
    private readonly Func<bool> _systemProxyProbe;

    public FlClashVpnController(FlClashConfig config, Func<bool>? systemProxyProbe = null)
    {
        _config = config;
        _systemProxyProbe = systemProxyProbe ?? SystemProxyState.IsEnabled;
    }

    public FlClashConfig Config => _config;

    public Task<IReadOnlyList<string>> ListNodesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    public Task SelectNodeAsync(string group, string node, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "FlClash 当前未开启 external-controller，无法在这里切换节点；请在 FlClash 界面操作。");

    public Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        if (!enabled && _config.Tun)
        {
            throw new NotSupportedException(
                "FlClash 正在 TUN 模式，系统代理开关无法关闭 VPN；请从 FlClash 关闭。");
        }

        SystemProxyState.SetEnabled(enabled, _config.ProxyServer);
        return Task.CompletedTask;
    }

    public FlClashRuntimeStatus GetStatus()
    {
        var proxyEnabled = _systemProxyProbe();
        var transportEnabled = _config.Tun || proxyEnabled;
        var enabled = _config.VpnEnabled && transportEnabled;

        var mode = !_config.VpnEnabled
            ? "未开启"
            : _config.Tun && proxyEnabled
                ? "TUN + 系统代理"
                : _config.Tun
                    ? "TUN 模式"
                    : proxyEnabled
                        ? "系统代理"
                        : "未启用";

        var message = enabled
            ? $"FlClash 运行中 · {mode}（{_config.ProxyServer}）"
            : _config.VpnEnabled
                ? "FlClash 运行中，但系统代理和 TUN 都未启用"
                : "FlClash 运行中，但 VPN 开关未开启";

        message += _config.HasExternalController
            ? " · 已开启外部控制，可自动切节点"
            : " · 未开启外部控制，切节点请在 FlClash 里操作";

        return new FlClashRuntimeStatus(enabled, mode, message);
    }
}

/// <summary>识别 FlClash 的三个真实进程名（FlClash / FlClashCore / FlClashHelperService）。</summary>
public sealed class FlClashVpnDetector : Butler.Core.Vpn.IVpnDetector
{
    private static readonly HashSet<string> ProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "flclash", "flclashcore", "flclashhelperservice", "flclash-helper-service", "flclash-core"
    };

    private readonly IProcessInventory _processes;
    private readonly Butler.Windows.Infrastructure.IAppLog _log;
    private readonly string _group;
    private readonly Func<FlClashConfig?>? _configProvider;

    public FlClashVpnDetector(
        IProcessInventory processes,
        Butler.Windows.Infrastructure.IAppLog log,
        string group,
        Func<FlClashConfig?>? configProvider = null)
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

        var config = _configProvider?.Invoke() ?? FlClashConfigReader.Read();
        if (config is null)
        {
            _log.Warn("检测到 FlClash 进程，但读取配置失败，按“运行中、状态未知”处理。");
            return new FlClashVpnController(new FlClashConfig(
                VpnEnabled: true,
                SystemProxy: false,
                Tun: false,
                MixedPort: 7890,
                ExternalController: null,
                Secret: null));
        }

        if (config.HasExternalController)
        {
            try
            {
                using var probe = ClashVpnController.CreateHttpClient(
                    config.ExternalController!, config.Secret);
                probe.Timeout = TimeSpan.FromMilliseconds(800);
                using var response = await probe.GetAsync("version", ct);
                if (response.IsSuccessStatusCode)
                {
                    _log.Info($"FlClash 外部控制已连接：{config.ExternalController}");
                    return new ClashVpnController(
                        ClashVpnController.CreateHttpClient(config.ExternalController!, config.Secret),
                        _group,
                        _log,
                        "FlClash",
                        manageTun: true,
                        mixedPort: config.MixedPort,
                        canAutoToggle: false);
                }
            }
            catch
            {
                // 控制端口没开或还没启动完成，退回只读状态适配器。
            }

            _log.Warn($"FlClash 配置了外部控制 {config.ExternalController}，但连接失败。");
        }

        return new FlClashVpnController(config);
    }
}
