using Butler.Core.Models;
using Butler.Windows.Models;
using Microsoft.Win32;

namespace Butler.Windows.Services;

/// <summary>主动建议：从启动项、后台程序、系统设置里找出“用户从没用过”的选项，只建议不擅自改。</summary>
public sealed class ProactiveSuggestionService
{
    private static readonly HashSet<string> IgnoredStartup = new(StringComparer.OrdinalIgnoreCase)
    {
        "SecurityHealth", "RtkAudUService", "igfxTray", "SunloginClient", "Everything",
        "ButlerIntelligence", "OneDrive",
        // VPN/代理属于基础设施，不提示关闭开机自启。
        "Clash", "Clash Verge", "clash-verge", "verge-mihomo", "mihomo",
        "FlClash", "FlClashCore", "v2rayN", "sing-box",
        // 音乐/媒体类：用户经常只是后台听歌，前台事件里看不到，不要误判为“没用过”。
        "KuGou", "KuGou8", "QQMusic", "CloudMusic", "Spotify", "PotPlayerMini64"
    };

    private readonly IStartupItemSource _startup;
    private readonly IProcessInventory _processes;
    private readonly Dictionary<string, DateTimeOffset> _lastSuggested = new();
    private readonly TimeSpan _cooldown;

    public ProactiveSuggestionService(
        IStartupItemSource startup,
        IProcessInventory processes,
        TimeSpan? cooldown = null)
    {
        _startup = startup;
        _processes = processes;
        _cooldown = cooldown ?? TimeSpan.FromHours(6);
    }

    public IReadOnlyList<ButlerSuggestion> Generate(
        IReadOnlyList<BehaviorEvent> events,
        DateTimeOffset now,
        string? currentStateName = null)
    {
        // 冷启动没有行为数据时不做“你从没用过”的判断，避免误伤。
        if (events.Count < 10)
            return Array.Empty<ButlerSuggestion>();

        var usedApps = new HashSet<string>(
            events.Where(e => !string.IsNullOrWhiteSpace(e.ForegroundApp))
                .Select(e => ForegroundAppClassifier.Normalize(e.ForegroundApp)),
            StringComparer.OrdinalIgnoreCase);

        var processSnapshot = _processes.GetProcesses();

        // 正在运行的启动项也算“在用”，避免把后台听歌/挂机的程序当成从没用过。
        var runningApps = new HashSet<string>(
            processSnapshot.Select(p => ForegroundAppClassifier.Normalize(p.Name)),
            StringComparer.OrdinalIgnoreCase);

        var startup = _startup.GetStartupItems();
        var startupNames = new HashSet<string>(
            startup.Select(s => AutostartManager.ExtractExecutableName(s.Command) ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);

        var suggestions = new List<ButlerSuggestion>();

        foreach (var item in startup.Where(s => s.Hive == "HKCU"))
        {
            var name = AutostartManager.ExtractExecutableName(item.Command);
            if (string.IsNullOrWhiteSpace(name)
                || IgnoredStartup.Contains(name)
                || IgnoredStartup.Contains(item.Name)
                || usedApps.Contains(name)
                || runningApps.Contains(name))
                continue;

            suggestions.Add(new ButlerSuggestion(
                ButlerSuggestionKind.Proactive,
                $"关闭开机自启「{item.Name}」？",
                "这个启动项每天开机都会运行，但行为记录里从没见你主动用过它。",
                new ButlerAction("set_system", $"autostart=off:{item.Name}"),
                0.85,
                Butler.Core.Policy.RiskLevel.Medium,
                Key: $"autostart:{item.Name}"));
        }

        var processes = processSnapshot
            .Where(p => p.WorkingSetBytes >= 500L * 1024 * 1024)
            .Where(p => !p.HasWindow)
            .Where(p => p.Id != Environment.ProcessId && !ProcessSafety.IsAncestor(p.Id))
            .Where(p => !ResourceReclaimer.ProtectedNames.Contains(ForegroundAppClassifier.Normalize(p.Name)))
            .Where(p => !ProcessSafety.IsVpnProcess(p.Name))
            .GroupBy(p => ForegroundAppClassifier.Normalize(p.Name), StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Name = g.Key,
                Bytes = g.Sum(p => p.WorkingSetBytes),
                Started = g.Min(p => p.StartTime)
            })
            .Where(p => !usedApps.Contains(p.Name)
                        && !startupNames.Contains(p.Name)
                        && !ResourceReclaimer.ProtectedNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase)
                        && p.Started is not null
                        && now - p.Started.Value >= TimeSpan.FromMinutes(30))
            .OrderByDescending(p => p.Bytes)
            .Take(2);

        foreach (var process in processes)
        {
            suggestions.Add(new ButlerSuggestion(
                ButlerSuggestionKind.Proactive,
                $"你一直开着「{process.Name}」",
                $"它已经运行了 {(now - process.Started!.Value).TotalHours:F0} 小时，占用 {process.Bytes / 1024d / 1024d:F0} MB，"
                + "但行为记录里从没见你用过。要不要关掉？",
                new ButlerAction("close_app", process.Name),
                0.6,
                Butler.Core.Policy.RiskLevel.Medium,
                Key: $"close:{process.Name}"));
        }

        if (suggestions.Count == 0
            && !string.IsNullOrWhiteSpace(currentStateName)
            && currentStateName.Contains("学习", StringComparison.Ordinal)
            && AreNotificationsEnabled())
        {
            suggestions.Add(new ButlerSuggestion(
                ButlerSuggestionKind.Proactive,
                "学习时要不要关掉通知？",
                "现在是学习状态，但系统通知仍然开着。关掉可以减少打断（随时可以再打开）。",
                new ButlerAction("set_system", "notifications=off"),
                0.7,
                Butler.Core.Policy.RiskLevel.Medium,
                Key: "notifications-off"));
        }

        return suggestions
            .Where(s => NotSuggestedRecently(s.Title, now))
            .Take(3)
            .ToList();
    }

    private bool NotSuggestedRecently(string key, DateTimeOffset now)
    {
        if (_lastSuggested.TryGetValue(key, out var last) && now - last < _cooldown)
            return false;

        _lastSuggested[key] = now;
        return true;
    }

    public static bool AreNotificationsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\PushNotifications", writable: false);
            return key?.GetValue("ToastEnabled") is not int value || value != 0;
        }
        catch
        {
            return true;
        }
    }
}
