using System.Diagnostics;
using System.Text;
using Butler.Core.Abstractions;
using Butler.Core.Models;
using Butler.Windows.Infrastructure;
using Butler.Windows.Interop;
using Microsoft.Win32;

namespace Butler.Windows.Services;

/// <summary>真正动系统的适配层：开网页/程序、关进程、跑脚本、改设置、清缓存、关机/重启。</summary>
public sealed class WindowsSystemAdapter : ISystemAdapter
{
    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "svchost", "dwm", "explorer", "sihost", "fontdrvhost", "ctfmon", "taskhostw",
        "runtimebroker", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "applicationframehost", "audiodg", "msmpeng", "securityhealthservice",
        "butler"
    };

    private readonly IAppLog _log;
    private readonly AutostartManager _autostart;
    private readonly PowerPlanController _powerPlans = new();

    public WindowsSystemAdapter(IAppLog log, AutostartManager autostart)
    {
        _log = log;
        _autostart = autostart;
    }

    public event Action<SystemActionPlan, string>? ActionExecuted;

    public void Execute(ButlerAction action)
    {
        if (!TryExecute(action, out var message))
            _log.Warn($"动作未执行：{action.Type} / {action.Payload} -> {message}");
    }

    public bool TryExecute(ButlerAction action, out string message) =>
        TryExecutePlan(SystemActionPlanner.Plan(action), out message);

    public bool TryExecutePlan(SystemActionPlan plan, out string message)
    {
        var ok = false;
        var target = plan.Target.Length <= 80 ? plan.Target : plan.Target[..80] + "…";
        _log.Info($"准备执行系统动作：{plan.Kind} {target}");

        try
        {
            ok = plan.Kind switch
            {
                SystemActionKind.OpenUrl => OpenUrl(plan, out message),
                SystemActionKind.LaunchApp => LaunchApp(plan, out message),
                SystemActionKind.CloseApp => CloseApp(plan, out message),
                SystemActionKind.RunScript => RunScript(plan, out message),
                SystemActionKind.CleanCache => CleanCache(out message),
                SystemActionKind.SetSystem => SetSystem(plan, out message),
                SystemActionKind.Power => Power(plan, out message),
                _ => Fail($"不支持的动作：{plan.Kind}", out message)
            };
        }
        catch (Exception ex)
        {
            _log.Error($"执行动作失败：{plan.Kind} {plan.Target}", ex);
            message = ex.Message;
            ok = false;
        }

        ActionExecuted?.Invoke(plan, message);
        return ok;
    }

    public static void TurnOffMonitor()
    {
        NativeMethods.SendMessage(
            NativeMethods.HWND_BROADCAST,
            NativeMethods.WM_SYSCOMMAND,
            new IntPtr(NativeMethods.SC_MONITORPOWER),
            new IntPtr(2));
    }

    private static bool OpenUrl(SystemActionPlan plan, out string message)
    {
        if (!Uri.TryCreate(plan.Target, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return Fail("只允许打开 http/https 网址", out message);
        }

        Process.Start(new ProcessStartInfo(plan.Target) { UseShellExecute = true });
        message = $"已打开 {plan.Target}";
        return true;
    }

    private static bool LaunchApp(SystemActionPlan plan, out string message)
    {
        var target = Environment.ExpandEnvironmentVariables(plan.Target);
        if (string.IsNullOrWhiteSpace(target))
            return Fail("启动程序缺少路径", out message);

        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        if (File.Exists(target))
            psi.WorkingDirectory = Path.GetDirectoryName(target);

        Process.Start(psi);
        message = $"已启动 {target}";
        return true;
    }

    private static bool CloseApp(SystemActionPlan plan, out string message)
    {
        var name = plan.Target;
        if (string.IsNullOrWhiteSpace(name))
            return Fail("关闭程序缺少进程名", out message);

        if (ProtectedProcesses.Contains(name)
            || string.Equals(name, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            return Fail($"拒绝关闭受保护进程 {name}", out message);

        var processes = Process.GetProcessesByName(name);
        if (processes.Length == 0)
            return Fail($"没有找到进程 {name}", out message);

        var closed = 0;
        foreach (var process in processes)
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId)
                    continue;

                try
                {
                    if (!process.CloseMainWindow())
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    else if (!process.WaitForExit(1500))
                    {
                        process.Kill(entireProcessTree: true);
                    }

                    closed++;
                }
                catch (Exception ex)
                {
                    message = $"关闭 {name} 失败：{ex.Message}";
                    return false;
                }
            }
        }

        message = $"已关闭 {closed} 个 {name} 进程";
        return closed > 0;
    }

    private static bool RunScript(SystemActionPlan plan, out string message)
    {
        var payload = plan.Target;
        if (string.IsNullOrWhiteSpace(payload))
            return Fail("脚本为空", out message);

        string arguments;
        if (File.Exists(payload) && payload.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{payload}\"";
        }
        else
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(payload));
            arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}";
        }

        var result = ProcessRunner.Run("powershell.exe", arguments, TimeSpan.FromSeconds(60));
        if (result.TimedOut)
            return Fail("脚本执行超时（60 秒）", out message);

        message = result.ExitCode == 0
            ? "脚本执行完成"
            : $"脚本退出码 {result.ExitCode}：{FirstLine(result.StdErr)}";
        return result.ExitCode == 0;
    }

    private bool SetSystem(SystemActionPlan plan, out string message)
    {
        if (plan.Settings is null || plan.Settings.Count == 0)
            return Fail("set_system 缺少 key=value 参数", out message);

        var notes = new List<string>();
        var ok = true;

        foreach (var (key, value) in plan.Settings)
        {
            switch (key)
            {
                case "power_plan":
                    if (_powerPlans.SetByName(value))
                        notes.Add($"电源计划 → {PowerPlans.NameOf(PowerPlans.Resolve(value))}");
                    else
                    {
                        notes.Add($"电源计划 {value} 切换失败");
                        ok = false;
                    }
                    break;

                case "notifications":
                    var enabled = value is "on" or "1" or "true" or "开";
                    SetNotifications(enabled);
                    notes.Add($"通知 → {(enabled ? "开" : "关")}");
                    break;

                case "volume":
                    var audioError = string.Empty;
                    if (int.TryParse(value, out var percent)
                        && CoreAudioVolume.TrySetVolume(percent, out audioError))
                        notes.Add($"音量 → {Math.Clamp(percent, 0, 100)}%");
                    else
                    {
                        notes.Add($"音量设置失败：{audioError}");
                        ok = false;
                    }
                    break;

                case "theme":
                    SetTheme(value is "dark" or "0" or "深色");
                    notes.Add($"主题 → {value}");
                    break;

                case "autostart":
                    var item = value.StartsWith("off:", StringComparison.OrdinalIgnoreCase)
                        ? value[4..]
                        : value;
                    if (_autostart.DisableStartupItem(item))
                        notes.Add($"已关闭启动项 {item}");
                    else
                    {
                        notes.Add($"未能关闭启动项 {item}（仅支持 HKCU）");
                        ok = false;
                    }
                    break;

                case "remote_access":
                    var wantRemote = value is "on" or "1" or "true" or "开";
                    if (RemoteAccessService.SetWindowsRdp(wantRemote, out var remoteMessage))
                        notes.Add(remoteMessage);
                    else
                    {
                        notes.Add(remoteMessage);
                        ok = false;
                    }
                    break;

                default:
                    notes.Add($"未知设置项 {key}");
                    ok = false;
                    break;
            }
        }

        message = string.Join("；", notes);
        return ok;
    }

    private static bool Power(SystemActionPlan plan, out string message)
    {
        var delay = int.TryParse(plan.Arguments, out var seconds) ? seconds : 60;
        switch (plan.Target)
        {
            case "shutdown":
                Process.Start("shutdown.exe", $"/s /t {delay}")?.Dispose();
                message = delay > 0 ? $"{delay} 秒后关机" : "正在关机";
                return true;

            case "restart":
                Process.Start("shutdown.exe", $"/r /t {delay}")?.Dispose();
                message = delay > 0 ? $"{delay} 秒后重启" : "正在重启";
                return true;

            case "abort":
                Process.Start("shutdown.exe", "/a")?.Dispose();
                message = "已取消关机";
                return true;

            case "lock":
                message = NativeMethods.LockWorkStation() ? "已锁屏" : "锁屏失败";
                return message == "已锁屏";

            case "sleep":
                var suspended = NativeMethods.SetSuspendState(false, false, false);
                message = suspended ? "正在睡眠" : "睡眠失败（可能被系统策略阻止）";
                return suspended;

            default:
                return Fail($"未知关机动作 {plan.Target}", out message);
        }
    }

    private static bool CleanCache(out string message)
    {
        var deleted = 0;
        long bytes = 0;
        var cutoff = DateTime.UtcNow.AddDays(-1);

        foreach (var dir in CacheDirectories())
        {
            foreach (var file in SafeEnumerateFiles(dir, 20000))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists || info.LastWriteTimeUtc > cutoff)
                        continue;

                    bytes += info.Length;
                    info.Delete();
                    deleted++;
                }
                catch
                {
                    // 正在被占用的缓存文件跳过。
                }
            }
        }

        message = $"已清理 {deleted} 个缓存文件，释放 {bytes / 1024d / 1024d:F1} MB";
        return true;
    }

    private static IEnumerable<string> CacheDirectories()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        yield return Path.GetTempPath();
        yield return Path.Combine(local, "Temp");
        yield return Path.Combine(local, "Microsoft", "Windows", "INetCache");
        yield return Path.Combine(local, "Microsoft", "Edge", "User Data", "Default", "Cache");
        yield return Path.Combine(local, "Google", "Chrome", "User Data", "Default", "Cache");
        yield return Path.Combine(local, "Google", "Chrome", "User Data", "Default", "Code Cache");
        yield return Path.Combine(windows, "Temp");
    }

    private static IEnumerable<string> SafeEnumerateFiles(string root, int limit)
    {
        if (!Directory.Exists(root))
            yield break;

        var stack = new Stack<string>();
        stack.Push(root);
        var count = 0;

        while (stack.Count > 0 && count < limit)
        {
            var dir = stack.Pop();
            string[] files;
            string[] dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
                if (++count >= limit)
                    yield break;
            }

            foreach (var child in dirs)
                stack.Push(child);
        }
    }

    private static void SetNotifications(bool enabled)
    {
        var value = enabled ? 1 : 0;
        using var key = Registry.CurrentUser.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\PushNotifications", writable: true);
        key?.SetValue("ToastEnabled", value, RegistryValueKind.DWord);

        using var global = Registry.CurrentUser.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", writable: true);
        global?.SetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED", value, RegistryValueKind.DWord);
    }

    private static void SetTheme(bool dark)
    {
        var value = dark ? 0 : 1;
        using var key = Registry.CurrentUser.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: true);
        key?.SetValue("AppsUseLightTheme", value, RegistryValueKind.DWord);
        key?.SetValue("SystemUsesLightTheme", value, RegistryValueKind.DWord);

        NativeMethods.SendMessageTimeout(
            NativeMethods.HWND_BROADCAST,
            NativeMethods.WM_SETTINGCHANGE,
            IntPtr.Zero,
            "ImmersiveColorSet",
            0x0002,
            1000,
            out _);
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(line) ? "(无输出)" : line.Trim();
    }

    private static bool Fail(string reason, out string message)
    {
        message = reason;
        return false;
    }
}
