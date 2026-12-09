using Butler.Core.Abstractions;
using Butler.Windows.Interop;
using Microsoft.Win32;

namespace Butler.Windows.Services.Vpn;

/// <summary>v2rayN 等没有稳定 HTTP 控制接口的客户端：通过系统代理开关来启停。</summary>
public sealed class SystemProxyVpnController : IVpnController
{
    private const string InternetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private readonly string _server;

    public SystemProxyVpnController(string server = "127.0.0.1:10809")
        => _server = server;

    public Task<IReadOnlyList<string>> ListNodesAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    public Task SelectNodeAsync(string group, string node, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        using var key = Registry.CurrentUser.OpenSubKey(InternetSettings, writable: true);
        if (key is null)
            throw new InvalidOperationException("无法打开 Internet Settings 注册表键");

        if (enabled)
        {
            key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            key.SetValue("ProxyServer", _server, RegistryValueKind.String);
        }
        else
        {
            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
        }

        NativeMethods.InternetSetOption(IntPtr.Zero, NativeMethods.INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
        NativeMethods.InternetSetOption(IntPtr.Zero, NativeMethods.INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
        return Task.CompletedTask;
    }
}
