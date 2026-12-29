using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using Microsoft.Win32;

namespace Butler.Windows.Services;

/// <summary>服务器状态：开启/关闭 Windows 远程桌面（RDP），并给出 Ubuntu 22.04 远程连接指引。</summary>
public static class RemoteAccessService
{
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
        return $"Windows 远程桌面：{rdp}（端口 3389，账号 {Environment.UserName}，本机 IP：{GetIPv4Addresses()}）。\n\n"
               + UbuntuGuide;
    }

    public static bool SetWindowsRdp(bool enabled, out string message)
    {
        var script = enabled
            ? "Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Terminal Server' " +
              "-Name fDenyTSConnections -Value 0 -Force; " +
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
