using Butler.Core.Abstractions;
using Butler.Core.Network;
using Butler.Core.Vpn;
using Butler.Windows.Infrastructure;
using Butler.Windows.Interop;
using Butler.Windows.Models;

namespace Butler.Windows.Services.Vpn;

public sealed record VpnStatus(
    bool Detected,
    string Name,
    bool Enabled,
    string? Node,
    string? Mode,
    string Message,
    bool CanAutoToggle = true)
{
    public static readonly VpnStatus NotDetected =
        new(false, "未检测到", false, null, null, "没有识别到 FlClash / Clash / v2rayN");
}

/// <summary>VPN 门面：识别 → 状态 → 切节点 / 开关 / 网页失败自动调整。</summary>
public sealed class VpnService : IDisposable
{
    private readonly Func<AppSettings> _settings;
    private readonly VpnManager _manager;
    private readonly IAppLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IVpnController? _controller;
    private DateTimeOffset _resolvedAt = DateTimeOffset.MinValue;

    public VpnService(Func<AppSettings> settings, IAppLog log, params IVpnDetector[] detectors)
    {
        _settings = settings;
        _log = log;
        _manager = new VpnManager(detectors);
    }

    public VpnStatus Status { get; private set; } = VpnStatus.NotDetected;

    public async Task<VpnStatus> RefreshAsync(bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await RefreshCoreAsync(force, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<VpnStatus> RefreshCoreAsync(bool force, CancellationToken ct)
    {
        var settings = _settings();
        if (!settings.VpnAutoDetect)
        {
            Status = VpnStatus.NotDetected with { Message = "已在设置中关闭 VPN 自动识别" };
            return Status;
        }

        if (_controller is null || force || DateTimeOffset.UtcNow - _resolvedAt > TimeSpan.FromSeconds(60))
        {
            var previous = _controller;
            _controller = await _manager.ResolveAsync(ct);
            _resolvedAt = DateTimeOffset.UtcNow;

            if (!ReferenceEquals(previous, _controller) && previous is IDisposable disposable)
                disposable.Dispose();
        }

        if (_controller is null)
        {
            Status = VpnStatus.NotDetected;
            return Status;
        }

        if (_controller is FlClashVpnController flclash)
        {
            var status = flclash.GetStatus();
            Status = new VpnStatus(
                true, "FlClash", status.Enabled, null, status.Mode, status.Message,
                CanAutoToggle: false);
            return Status;
        }

        if (_controller is ClashVpnController clash)
        {
            try
            {
                var status = await clash.GetStatusAsync(ct);
                if (status is null)
                {
                    Status = new VpnStatus(true, "Clash", true, null, null, "已连接控制端口，但读不到节点组");
                }
                else
                {
                    var systemProxyOn = SystemProxyState.IsEnabled();
                    var enabled = clash.ManageSystemProxy
                        ? systemProxyOn
                        : clash.ManageTun
                            ? status.Tun == true || systemProxyOn
                            : !string.Equals(status.Mode, "direct", StringComparison.OrdinalIgnoreCase);

                    var transport = clash.ManageSystemProxy
                        ? systemProxyOn
                            ? "系统代理"
                            : "未启用"
                        : clash.ManageTun
                            ? status.Tun == true
                                ? "TUN"
                                : systemProxyOn
                                    ? "系统代理"
                                    : "未启用"
                            : enabled
                                ? "代理"
                                : "直连";

                    var message = enabled
                        ? $"{clash.DisplayName} · {transport} · 节点：{status.Node ?? "未知"}（{status.Mode}）"
                        : $"{clash.DisplayName} · {transport}";

                    Status = new VpnStatus(
                        true, clash.DisplayName, enabled, status.Node, status.Mode, message,
                        CanAutoToggle: clash.CanAutoToggle);
                }
            }
            catch (Exception ex)
            {
                _controller = null;
                Status = VpnStatus.NotDetected with { Message = $"读取 Clash 状态失败：{ex.Message}" };
            }

            return Status;
        }

        var proxyEnabled = SystemProxyState.IsEnabled();
        Status = new VpnStatus(
            true, "v2rayN", proxyEnabled, null, null,
            proxyEnabled ? "系统代理已开启" : "系统代理已关闭");
        return Status;
    }

    public async Task<string> SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await EnsureControllerAsync(ct) is null)
                return "没有识别到可控制的 VPN 客户端";

            await _controller!.SetEnabledAsync(enabled, ct);
            _log.Info($"VPN {(enabled ? "开启" : "关闭")}");
            await RefreshCoreAsync(force: true, ct);
            return enabled ? "VPN 已开启" : "VPN 已关闭";
        }
        catch (Exception ex)
        {
            _log.Error("切换 VPN 失败", ex);
            return $"切换 VPN 失败：{ex.Message}";
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> SelectFastestAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var controller = await EnsureControllerAsync(ct);
            if (controller is FlClashVpnController)
            {
                return "FlClash 当前未开启 external-controller，无法在这里测速切节点；"
                       + "请在 FlClash 里切换，或在 FlClash 设置中开启外部控制后重试。";
            }

            if (controller is not ClashVpnController clash)
                return "当前 VPN 客户端不支持节点切换（仅 Clash 系）";

            var node = await clash.SelectFastestNodeAsync(_settings().VpnGroup, ct);
            await RefreshCoreAsync(force: true, ct);
            return node is null ? "没有测到可用节点" : $"已切换到最低延迟节点：{node}";
        }
        catch (Exception ex)
        {
            _log.Error("VPN 测速选节点失败", ex);
            return $"选择节点失败：{ex.Message}";
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> AutoAdjustAsync(CancellationToken ct = default)
    {
        if (!_settings().VpnAutoAdjust)
            return null;

        await _gate.WaitAsync(ct);
        try
        {
            if (await EnsureControllerAsync(ct) is null)
                return "网页加载失败，但没有识别到可自动调整的 VPN";

            if (_controller is FlClashVpnController flclash)
            {
                try
                {
                    await flclash.SetEnabledAsync(true, ct);
                    await RefreshCoreAsync(force: true, ct);
                    return "网页加载失败，已尝试开启 FlClash 系统代理；节点切换请在 FlClash 里操作。";
                }
                catch (Exception ex)
                {
                    _log.Error("FlClash 自动调整失败", ex);
                    return $"FlClash 自动调整失败：{ex.Message}";
                }
            }

            if (_controller is ClashVpnController clash)
            {
                try
                {
                    var node = await clash.SelectFastestNodeAsync(_settings().VpnGroup, ct);
                    await RefreshCoreAsync(force: true, ct);
                    return node is null
                        ? "网页加载失败，但没有测到可用节点"
                        : $"网页加载失败，已切换到最低延迟节点：{node}";
                }
                catch (Exception ex)
                {
                    _log.Error("Clash 节点自动切换失败", ex);
                    return $"节点自动切换失败：{ex.Message}";
                }
            }

            try
            {
                var adjuster = new VpnAutoAdjuster(_controller!, _settings().VpnGroup);
                var message = await adjuster.HandleAsync(WebStatus.Failed, ct);
                await RefreshCoreAsync(force: true, ct);
                return message;
            }
            catch (Exception ex)
            {
                _log.Error("VPN 自动调整失败", ex);
                return $"VPN 自动调整失败：{ex.Message}";
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>选一个和当前不同区域的节点（香港/新加坡/美国/台湾优先），用于页面仍打不开时换个出口。</summary>
    public async Task<string> SelectRegionNodeAsync(string? preferredRegion = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await EnsureControllerAsync(ct) is not ClashVpnController clash)
                return "当前 VPN 客户端不支持节点切换（仅 Clash 系）";

            var nodes = await clash.ListNodesAsync(ct);
            var current = (await clash.GetStatusAsync(ct))?.Node;
            string? picked = null;

            var regions = preferredRegion is null
                ? new[] { "美国", "日本", "新加坡", "台湾", "香港" }
                : new[] { preferredRegion }.Concat(new[] { "美国", "日本", "新加坡", "台湾" }).ToArray();

            foreach (var region in regions)
            {
                picked = nodes.FirstOrDefault(n =>
                    n.Contains(region, StringComparison.Ordinal)
                    && !string.Equals(n, current, StringComparison.OrdinalIgnoreCase));
                if (picked is not null)
                    break;
            }

            picked ??= nodes.FirstOrDefault(n =>
                !string.Equals(n, current, StringComparison.OrdinalIgnoreCase));

            if (picked is null)
                return "没有找到可切换的节点";

            await clash.SelectNodeAsync(_settings().VpnGroup, picked, ct);
            await RefreshCoreAsync(force: true, ct);
            return $"已切换区域节点：{picked}";
        }
        catch (Exception ex)
        {
            _log.Warn($"切换区域节点失败：{ex.Message}");
            return $"切换区域节点失败：{ex.Message}";
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>当前前台程序是否有走代理的活跃连接（Clash 系客户端才支持）。</summary>
    public async Task<bool> HasActiveProxiedTrafficAsync(string? foregroundProcess, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!Status.Enabled || _controller is not ClashVpnController clash)
                return false;

            return await clash.HasActiveProxiedConnectionAsync(foregroundProcess, ct);
        }
        catch
        {
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>VPN 已开启时检查当前节点延迟；过高或测不通就切到最低延迟节点。</summary>
    public async Task<string?> EnsureHealthyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!Status.Enabled || _controller is not ClashVpnController clash)
                return null;

            var status = await clash.GetStatusAsync(ct);
            if (string.IsNullOrWhiteSpace(status?.Node))
                return null;

            // 订阅信息条目（剩余流量/套餐到期）不是真节点，直接换掉。
            if (!ClashVpnController.IsRealNode(status!.Node))
            {
                var real = await clash.SelectFastestNodeAsync(_settings().VpnGroup, ct);
                await RefreshCoreAsync(force: true, ct);
                return real is null
                    ? "当前节点不是可用节点，且没有测到替代节点"
                    : $"当前节点不是可用节点，已切换到 {real}";
            }

            // 自动选择/节点选择这类是策略组，没有直接的 delay，交给组自己的 URLTest。
            if (await clash.IsGroupAsync(status.Node!, ct))
                return null;

            int delay;
            try
            {
                delay = await clash.GetNodeDelayAsync(status!.Node!, ct);
            }
            catch
            {
                delay = int.MaxValue;
            }

            if (delay <= 2000)
                return null;

            var node = await clash.SelectFastestNodeAsync(_settings().VpnGroup, ct);
            await RefreshCoreAsync(force: true, ct);
            return node is null
                ? "当前节点延迟过高，且没有测到可用节点"
                : $"节点 {status.Node} 延迟 {delay}ms，已切换到 {node}";
        }
        catch (Exception ex)
        {
            _log.Warn($"检查 VPN 节点健康失败：{ex.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IVpnController?> EnsureControllerAsync(CancellationToken ct)
    {
        if (_controller is null)
            await RefreshCoreAsync(force: true, ct);
        return _controller;
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            if (_controller is IDisposable disposable)
                disposable.Dispose();
            _controller = null;
        }
        finally
        {
            _gate.Release();
        }
    }
}

public static class SystemProxyState
{
    private const string InternetSettings =
        @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                InternetSettings, writable: false);
            return key?.GetValue("ProxyEnable") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    public static string? GetProxyServer()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                InternetSettings, writable: false);
            return key?.GetValue("ProxyServer") as string;
        }
        catch
        {
            return null;
        }
    }

    public static void SetEnabled(bool enabled, string proxyServer)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            InternetSettings, writable: true);
        if (key is null)
            throw new InvalidOperationException("无法写入 Internet Settings");

        if (enabled)
        {
            key.SetValue("ProxyEnable", 1, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("ProxyServer", proxyServer, Microsoft.Win32.RegistryValueKind.String);
        }
        else
        {
            key.SetValue("ProxyEnable", 0, Microsoft.Win32.RegistryValueKind.DWord);
        }

        NativeMethods.InternetSetOption(
            IntPtr.Zero, NativeMethods.INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
        NativeMethods.InternetSetOption(
            IntPtr.Zero, NativeMethods.INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
    }
}
