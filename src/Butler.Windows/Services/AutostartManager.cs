using Microsoft.Win32;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services;

public sealed record StartupItem(string Name, string Command, string Hive);

public interface IStartupItemSource
{
    IReadOnlyList<StartupItem> GetStartupItems();
}

/// <summary>开机自启（HKCU Run）+ 启动项枚举，用于“你从没用过这个自启项”的建议。</summary>
public sealed class AutostartManager : IStartupItemSource
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ButlerIntelligence";
    private readonly IAppLog _log;

    public AutostartManager(IAppLog log) => _log = log;

    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
                return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
            }
            catch
            {
                return false;
            }
        }
    }

    public bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key is null)
                return false;

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }

            var command = BuildSelfCommand();
            if (command is null)
            {
                _log.Warn("无法确定当前可执行文件路径，开机自启未设置。");
                return false;
            }

            key.SetValue(ValueName, command, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("设置开机自启失败", ex);
            return false;
        }
    }

    public IReadOnlyList<StartupItem> GetStartupItems()
    {
        var items = new List<StartupItem>();
        ReadHive(Registry.CurrentUser, "HKCU", items);
        try
        {
            ReadHive(Registry.LocalMachine, "HKLM", items);
        }
        catch (Exception ex)
        {
            _log.Warn($"读取 HKLM 启动项失败：{ex.Message}");
        }

        return items;
    }

    /// <summary>只删除 HKCU 下的启动项（不需要管理员权限）。</summary>
    public bool DisableStartupItem(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null)
                return false;

            foreach (var valueName in key.GetValueNames())
            {
                var command = key.GetValue(valueName) as string ?? string.Empty;
                if (string.Equals(valueName, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ExtractExecutableName(command), name, StringComparison.OrdinalIgnoreCase))
                {
                    key.DeleteValue(valueName, throwOnMissingValue: false);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"关闭启动项 {name} 失败", ex);
        }

        return false;
    }

    public static string? ExtractExecutableName(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        var text = command.Trim();
        string token;
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            token = end > 1 ? text[1..end] : text.Trim('"');
        }
        else
        {
            var space = text.IndexOf(' ');
            token = space > 0 ? text[..space] : text;
        }

        token = Environment.ExpandEnvironmentVariables(token);
        var file = Path.GetFileName(token);
        return string.IsNullOrWhiteSpace(file)
            ? null
            : ForegroundAppClassifier.Normalize(file);
    }

    private static void ReadHive(RegistryKey root, string hive, List<StartupItem> items)
    {
        using var key = root.OpenSubKey(RunKey, writable: false);
        if (key is null)
            return;

        foreach (var name in key.GetValueNames())
        {
            if (key.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command))
                continue;
            items.Add(new StartupItem(name, command, hive));
        }
    }

    private static string? BuildSelfCommand()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
            return null;

        if (string.Equals(Path.GetFileName(exe), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            // 单文件发布时 Assembly.Location 为空，这里用已知的输出文件名兜底。
            var dll = Path.Combine(AppContext.BaseDirectory, "Butler.dll");
            return File.Exists(dll)
                ? $"\"{exe}\" \"{dll}\" --background"
                : null;
        }

        return $"\"{exe}\" --background";
    }
}
