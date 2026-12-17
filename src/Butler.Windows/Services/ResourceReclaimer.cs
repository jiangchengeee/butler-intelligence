using Butler.Core.Abstractions;
using Butler.Core.Models;
using Butler.Core.Optimization;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;

namespace Butler.Windows.Services;

/// <summary>
/// 后台资源清理：用行为记录判断“这个程序是不是一直没被用过”，
/// 再交给核心层 ResourceDecider 按 90% 规则决定自动关 / 询问 / 不动。
/// </summary>
public sealed class ResourceReclaimer
{
    private const long MinimumWorkingSet = 300L * 1024 * 1024;

    /// <summary>即使置信度很高也不自动杀：游戏平台 / 通讯 / 同步 / 安全类后台，误杀代价太大。</summary>
    private static readonly HashSet<string> AutoCloseGuards = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "epicgameslauncher", "battle.net", "riotclientservices",
        "galaxyclient", "ubisoftconnect", "eaapp", "wegame", "discord", "qq", "wechat",
        "wechatappex", "dingtalk", "telegram", "slack", "teams", "ms-teams", "zoom",
        "onedrive", "dropbox", "googledrivefs", "baidunetdisk", "cloudmusic", "spotify",
        "qqmusic", "kugou", "potplayermini64", "vlc", "obs64", "obs32",
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi"
    };

    private static readonly HashSet<string> Whitelist = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "svchost", "system", "registry", "csrss", "winlogon", "wininit",
        "services", "lsass", "smss", "sihost", "fontdrvhost", "ctfmon", "taskhostw",
        "runtimebroker", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "applicationframehost", "audiodg", "msmpeng", "securityhealthservice",
        "nissrv", "searchindexer", "butler", "nvcontainer", "nvdisplay.container",
        "armourycrate", "asusfancontrolservice", "rtkauduservice", "igfxtray",
        "memory compression", "msedgewebview2", "kugou", "kugou8", "qqmusic", "cloudmusic",
        "clash", "clash-verge", "clash verge", "verge-mihomo", "mihomo", "flclash", "flclashcore",
        "v2ray", "v2rayn", "xray", "sing-box", "nekoray",
        "l-connect-service", "l-connect", "lconnect", "lianli",
        "ollama", "ollama app", "llama-server", "llama-server.exe", "llama.cpp",
        // WPS / 金山 PDF 的后台辅助进程：用完自己会退，关掉没有收益。
        "kspdfocrworker", "ksolaunch", "ksomisc", "wpscloudsvr", "wpscenter", "wpsupdate", "wpsnotify",

        // 开发运行时 / 终端 / 构建工具：关掉它们等于直接关掉用户的开发环境，
        // 尤其 node 往往还是 Butler / DSH / VS Code 的宿主进程。
        "node", "nodejs", "npm", "npx", "pnpm", "yarn",
        "dotnet", "msbuild", "vbcscompiler", "roslyn", "csc",
        "python", "pythonw", "py", "pip", "java", "javaw", "javac",
        "pwsh", "powershell", "powershell_ise", "cmd", "conhost",
        "windowsterminal", "wt", "code", "code - insiders", "devenv",
        "rider64", "idea64", "pycharm64", "webstorm64", "goland64", "clion64",
        "git", "git-bash", "bash", "wsl", "wslhost", "vmmem", "vmmemwsl",
        "docker", "dockerd", "com.docker.backend", "postgres", "mysqld",
        "mongod", "redis-server", "nginx", "caddy", "sshd", "ssh"
    };

    private readonly IProcessInventory _processes;
    private readonly IEventStore _events;
    private readonly WindowsSystemAdapter? _adapter;
    private readonly Func<AppSettings> _settings;
    private readonly IAppLog _log;

    public ResourceReclaimer(
        IProcessInventory processes,
        IEventStore events,
        Func<AppSettings> settings,
        IAppLog log,
        WindowsSystemAdapter? adapter = null)
    {
        _processes = processes;
        _events = events;
        _settings = settings;
        _log = log;
        _adapter = adapter;
    }

    public IReadOnlyList<ButlerSuggestion> Scan(
        DateTimeOffset now,
        string? foregroundApp,
        IReadOnlyCollection<string>? startupNames = null)
    {
        var settings = _settings();
        var events = _events.GetAll();
        var lastSeen = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var evt in events.Where(e => !string.IsNullOrWhiteSpace(e.ForegroundApp)))
        {
            var app = ForegroundAppClassifier.Normalize(evt.ForegroundApp);
            if (!lastSeen.TryGetValue(app, out var seen) || evt.Timestamp > seen)
                lastSeen[app] = evt.Timestamp;
        }

        var foreground = ForegroundAppClassifier.Normalize(foregroundApp);
        var startup = new HashSet<string>(
            (startupNames ?? Array.Empty<string>())
                .Select(ForegroundAppClassifier.Normalize),
            StringComparer.OrdinalIgnoreCase);

        var groups = _processes.GetProcesses()
            .Where(p => p.WorkingSetBytes >= MinimumWorkingSet)
            .Where(p => p.Id != Environment.ProcessId && !ProcessSafety.IsAncestor(p.Id))
            .GroupBy(p => ForegroundAppClassifier.Normalize(p.Name), StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Name = g.Key,
                Bytes = g.Sum(p => p.WorkingSetBytes),
                Started = g.Min(p => p.StartTime),
                HasWindow = g.Any(p => p.HasWindow)
            })
            .Where(p => !Whitelist.Contains(p.Name)
                        && !string.Equals(p.Name, foreground, StringComparison.OrdinalIgnoreCase)
                        && !startup.Contains(p.Name))
            .OrderByDescending(p => p.Bytes)
            .Take(10);

        var suggestions = new List<ButlerSuggestion>();
        foreach (var group in groups)
        {
            var confidence = EstimateNotNeeded(group.Name, group.Started, now, lastSeen, out var reason);
            if (confidence <= 0)
                continue;

            var decision = ResourceDecider.Decide(group.Name, ResourceType.Memory, confidence);
            if (decision.Kind == ResourceActionKind.Ignore)
                continue;

            var memory = $"{group.Bytes / 1024d / 1024d:F0} MB";
            var description = $"{reason} 当前占用 {memory} 内存。";

            if (decision.Kind == ResourceActionKind.AutoClose
                && !AutoCloseGuards.Contains(group.Name)
                && settings.AllowAutoCloseBackgroundApps
                && settings.Permission != AiPermissionMode.ReadOnly
                && _adapter is not null)
            {
                // 先写审计日志：即使关闭动作把宿主进程一起带走，也能查到是谁做的。
                _log.Warn($"准备按 90% 规则自动关闭后台程序 {group.Name}（{memory}）");
                var action = new ButlerAction("close_app", group.Name);
                if (_adapter.TryExecute(action, out var message))
                {
                    _events.Append(new BehaviorEvent(
                        now, "system", "auto_close", group.Name, null, 0));
                    _log.Info($"按 90% 规则自动关闭后台程序 {group.Name}：{message}");
                    continue;
                }
            }

            suggestions.Add(new ButlerSuggestion(
                ButlerSuggestionKind.Resource,
                $"关掉「{group.Name}」？",
                description,
                new ButlerAction("close_app", group.Name),
                confidence,
                Butler.Core.Policy.RiskLevel.Medium,
                Key: $"resource:{group.Name}"));
        }

        return suggestions.Take(2).ToList();
    }

    private static double EstimateNotNeeded(
        string name,
        DateTimeOffset? started,
        DateTimeOffset now,
        IReadOnlyDictionary<string, DateTimeOffset> lastSeen,
        out string reason)
    {
        var runningFor = started is null ? TimeSpan.Zero : now - started.Value;

        if (!lastSeen.TryGetValue(name, out var seen))
        {
            if (runningFor >= TimeSpan.FromHours(1))
            {
                reason = "行为记录里从没出现过，且已经运行超过 1 小时。";
                return 0.95;
            }

            reason = "行为记录里从没出现过。";
            return 0.55;
        }

        var idleDays = (now - seen).TotalDays;
        if (idleDays >= 14 && runningFor >= TimeSpan.FromHours(1))
        {
            reason = $"已经 {idleDays:F0} 天没有出现在前台。";
            return 0.92;
        }

        if (idleDays >= 2 && runningFor >= TimeSpan.FromHours(1))
        {
            reason = $"已经 {idleDays:F0} 天没有出现在前台。";
            return 0.6;
        }

        reason = string.Empty;
        return 0;
    }

    public static IReadOnlyCollection<string> ProtectedNames => Whitelist;
}
