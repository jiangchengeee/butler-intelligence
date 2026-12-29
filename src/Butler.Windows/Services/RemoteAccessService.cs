using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Butler.Windows.Services;

/// <summary>服务器状态：开启/关闭 Windows 远程桌面（RDP），并给出 Ubuntu 22.04 远程连接指引。</summary>
public static class RemoteAccessService
{
    private static readonly Regex CidrPattern = new(
        @"^(?:\d{1,3}\.){3}\d{1,3}(?:/\d{1,2})?$");

    public static string UbuntuGuide =>
        """
        Ubuntu 22.04 远程连接（在 Ubuntu 上执行）：
        1. sudo apt update && sudo apt install -y openssh-server
        2. sudo systemctl enable --now ssh
        3. sudo ufw allow 22/tcp
        4. ip -4 addr show        # 查看 IP
        Windows 连接：ssh 用户名@IP
        图形桌面（可选 xrdp）：
           sudo apt install -y xrdp && sudo systemctl enable --now xrdp && sudo ufw allow 3389/tcp
           然后 Windows「远程桌面连接」→ IP。
        提示：先给 Ubuntu 账号设密码；只建议局域网或 VPN 内使用，不要把 22/3389 直接暴露公网。
        """;

    public static bool IsWindowsRdpEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Terminal Server");
            return key?.GetValue("fDenyTSConnections") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    public static string GetIPv4Addresses()
    {
        try
        {
            var list = new List<string>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                foreach (var address in nic.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                        list.Add(address.Address.ToString());
                }
            }

            return list.Count == 0 ? "未找到" : string.Join(" / ", list.Distinct());
        }
        catch
        {
            return "未知";
        }
    }

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static string Describe()
    {
        var rdp = IsWindowsRdpEnabled() ? "已开启" : "未开启";
        var nla = IsNlaEnabled() ? "已启用" : "未启用";
        return $"Windows 远程桌面：{rdp}（端口 3389，账号 {Environment.UserName}，本机 IP：{GetIPv4Addresses()}；"
               + $"NLA：{nla}）。\n\n"
               + UbuntuGuide;
    }

    /// <summary>直连查询公网出口 IP（不走系统代理/Clash）。</summary>
    public static async Task<string> GetPublicIpAsync(CancellationToken ct = default)
    {
        try
        {
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectTimeout = TimeSpan.FromSeconds(4)
            };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
            var text = await http.GetStringAsync("https://ipinfo.io/ip", ct);
            return text.Trim();
        }
        catch (Exception ex)
        {
            return $"获取失败（{ex.Message}）";
        }
    }

    public static bool IsNlaEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp");
            return key?.GetValue("UserAuthentication") is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>解析并校验允许远程连接的来源 IP/CIDR 列表。</summary>
    public static IReadOnlyList<string> ParseAllowedIps(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;

        foreach (var raw in text.Split(new[] { ',', '，', ';', '；', ' ', '\n', '\r' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var item = raw.Trim();
            if (item.Length == 0 || !CidrPattern.IsMatch(item))
                continue;
            if (!item.Contains('/'))
            {
                if (!IPAddress.TryParse(item, out var address)
                    || address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
            }
            else
            {
                var parts = item.Split('/');
                if (!IPAddress.TryParse(parts[0], out var address)
                    || address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (!int.TryParse(parts[1], out var bits) || bits < 0 || bits > 32)
                    continue;
            }

            if (!result.Contains(item, StringComparer.OrdinalIgnoreCase))
                result.Add(item);
        }

        return result;
    }

    /// <summary>默认安全来源：局域网 /24 + Tailscale 虚拟内网（100.64.0.0/10）。</summary>
    public static IReadOnlyList<string> DefaultAllowedIps()
    {
        var result = new List<string> { "100.64.0.0/10" };
        foreach (var ip in GetIPv4Addresses().Split(new[] { ' ', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = ip.Split('.');
            if (parts.Length == 4 && int.TryParse(parts[0], out var a) && int.TryParse(parts[1], out var b)
                && int.TryParse(parts[2], out var c))
            {
                result.Add($"{a}.{b}.{c}.0/24");
                break;
            }
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>限制 RDP 来源 IP：显式列表优先；为空且未允许公网时只允许局域网 + Tailscale。</summary>
    public static bool ApplyAllowedIps(
        string? allowedIps, out string message, bool allowPublic = false)
    {
        var list = ParseAllowedIps(allowedIps);
        var mode = "限制来源";
        if (list.Count == 0)
        {
            if (allowPublic)
            {
                list = new List<string>();
                mode = "允许公网";
            }
            else
            {
                list = DefaultAllowedIps().ToList();
                mode = "仅局域网 + Tailscale";
            }
        }

        var addressScript = list.Count == 0
            ? "Set-NetFirewallRule -DisplayGroup 'Remote Desktop' -RemoteAddress Any"
            : "Set-NetFirewallRule -DisplayGroup 'Remote Desktop' -RemoteAddress @("
              + string.Join(",", list.Select(x => $"'{x}'")) + ")";

        var ok = RunElevatedPowerShell(addressScript, out var error);
        if (!ok)
        {
            message = $"设置远程来源限制失败：{error}";
            return false;
        }

        message = list.Count == 0
            ? "远程来源限制：不限（公网任意 IP 可访问；已启用 NLA + 账户锁定，小心暴露）。"
            : $"远程来源限制（{mode}）：只允许 {string.Join("、", list)} 访问 3389。";
        return true;
    }

    private static bool RunElevatedPowerShell(string script, out string error)
    {
        error = string.Empty;
        try
        {
            var startInfo = new ProcessStartInfo(
                "powershell",
                $"-NoProfile -ExecutionPolicy Bypass -Command \"{script}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };

            if (!IsAdministrator())
            {
                startInfo.Verb = "runas";
                startInfo.UseShellExecute = true;
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error = "无法启动管理员进程";
                return false;
            }

            if (!process.WaitForExit(60000))
            {
                error = "等待管理员授权超时";
                return false;
            }

            if (process.ExitCode != 0)
            {
                error = $"exit {process.ExitCode}";
                return false;
            }

            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            error = "已取消管理员授权";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool SetWindowsRdp(bool enabled, out string message)
    {
        var script = enabled
            ? "Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Terminal Server' " +
              "-Name fDenyTSConnections -Value 0 -Force; " +
              "Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Terminal Server\\WinStations\\RDP-Tcp' " +
              "-Name UserAuthentication -Value 1 -Force; " +
              "net accounts /lockoutthreshold:5 /lockoutduration:15 /lockoutwindow:15 | Out-Null; " +
              "Enable-NetFirewallRule -DisplayGroup 'Remote Desktop'; " +
              "Set-Service TermService -StartupType Automatic; Start-Service TermService"
            : "Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Terminal Server' " +
              "-Name fDenyTSConnections -Value 1 -Force; " +
              "Disable-NetFirewallRule -DisplayGroup 'Remote Desktop'";

        try
        {
            var startInfo = new ProcessStartInfo(
                "powershell",
                $"-NoProfile -ExecutionPolicy Bypass -Command \"{script}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };

            if (!IsAdministrator())
            {
                // 修改 HKLM 需要管理员：弹 UAC 让用户确认。
                startInfo.Verb = "runas";
                startInfo.UseShellExecute = true;
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                message = "无法启动管理员进程。";
                return false;
            }

            if (!process.WaitForExit(60000))
            {
                message = "等待管理员授权/执行超时。";
                return false;
            }

            if (process.ExitCode == 0)
            {
                message = enabled
                    ? "Windows 远程桌面已开启（端口 3389）。"
                    : "Windows 远程桌面已关闭（端口 3389）。";
                return true;
            }

            message = enabled
                ? "开启 Windows 远程桌面失败。"
                : "关闭 Windows 远程桌面失败。";
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            message = "已取消管理员授权，远程桌面未修改。";
            return false;
        }
        catch (Exception ex)
        {
            message = $"设置远程桌面失败：{ex.Message}";
            return false;
        }
    }
}
