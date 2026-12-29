using Butler.Core.Models;

namespace Butler.Windows.Models;

/// <summary>AI 权限模式：只读（默认）只给建议；半自动按置信度执行；全自动允许 AI 直接改序列。</summary>
public enum AiPermissionMode
{
    ReadOnly,
    SemiAuto,
    FullAuto
}

public enum IdleBehavior
{
    PowerSaver,
    PowerSaverAndMonitorOff,
    Sleep
}

/// <summary>用户可持久化的状态定义（内置状态 + 用户/AI 添加的状态）。</summary>
public sealed record StateDefinition(
    string Id,
    string Name,
    string Description,
    List<ButlerAction> Sequence);

/// <summary>桌面端配置，保存在 %APPDATA%\Butler\settings.json。</summary>
public sealed class AppSettings
{
    public bool ApiEnabled { get; set; } = true;
    public int ApiPort { get; set; } = 5080;

    public bool AlwaysOnTop { get; set; } = true;
    public bool AutoStart { get; set; }
    public bool StartMinimized { get; set; }

    public AiPermissionMode Permission { get; set; } = AiPermissionMode.ReadOnly;

    /// <summary>是否允许在 90% 以上置信度时真正关闭后台程序。默认关闭，先只建议。</summary>
    public bool AllowAutoCloseBackgroundApps { get; set; }

    public bool OllamaEnabled { get; set; } = true;
    public string OllamaBaseUrl { get; set; } = "http://localhost:11434";
    public string OllamaModel { get; set; } = "qwen2.5:3b";
    public string OllamaKeepAlive { get; set; } = "5m";

    /// <summary>可选；优先读环境变量 DEEPSEEK_API_KEY，避免把 key 写进配置文件。</summary>
    public string DeepSeekApiKey { get; set; } = string.Empty;

    public bool VpnAutoDetect { get; set; } = true;
    public string VpnControllerUrl { get; set; } = "http://127.0.0.1:9090";
    public string VpnSecret { get; set; } = string.Empty;
    public string VpnGroup { get; set; } = "PROXY";
    public bool VpnAutoAdjust { get; set; } = true;

    /// <summary>离开外网站点多少分钟后自动关闭 VPN；0 表示不自动关闭。</summary>
    public int VpnIdleDisableMinutes { get; set; } = 5;

    /// <summary>true：VPN 开着（包括手动开的）就由按需策略接管，不在外网超时后自动关；false：只关 Butler 自己开的。</summary>
    public bool VpnAdoptExisting { get; set; } = true;

    public int IdleMinutes { get; set; } = 15;

    /// <summary>管家窗口多少分钟没有交互后自动最小化到任务栏；0 = 不自动最小化。默认 3 分钟。</summary>
    public int UiAutoMinimizeMinutes { get; set; } = 3;
    public IdleBehavior IdleBehavior { get; set; } = IdleBehavior.PowerSaverAndMonitorOff;

    public int ForegroundPollSeconds { get; set; } = 5;
    public int MetricsPollSeconds { get; set; } = 5;
    public int SuggestionIntervalMinutes { get; set; } = 10;

    /// <summary>新装/新数据先安静学习多少小时再开始主动建议；0 = 不等待。</summary>
    public int LearningWarmupHours { get; set; } = 24;

    /// <summary>检测到 FlClash 且没装 Clash Verge 时，自动安装 Clash Verge 并迁移 FlClash 配置。</summary>
    public bool ClashVergeAutoSetup { get; set; } = true;

    /// <summary>本地小模型：缺失时自动安装 Ollama 并下载配置的模型。</summary>
    public bool AutoSetupLocalModel { get; set; } = true;

    /// <summary>学习状态下每隔多少分钟从本地题库自动问一道题；0 = 不自动出题。</summary>
    public int AutoQuizMinutes { get; set; } = 15;

    /// <summary>用户声明的当前学习主题（如「C++ 继承」），用于题库匹配兜底。</summary>
    public string StudyTopic { get; set; } = string.Empty;

    /// <summary>出题卡片多少分钟没人点就自动收起；默认 15。</summary>
    public int QuizCardMinutes { get; set; } = 15;

    /// <summary>出题后多少分钟没作答就弹卡片问要不要看解析；默认 10。</summary>
    public int QuizExplainMinutes { get; set; } = 10;

    /// <summary>出题后多少分钟仍无任何操作就放弃这道题并重置出题计时；默认 15。</summary>
    public int QuizPendingMinutes { get; set; } = 15;

    /// <summary>同一道题多少小时内不再重复出现；默认 24。</summary>
    public int QuizRepeatHours { get; set; } = 24;

    /// <summary>标题关键词认不出来时，是否让模型判断当前内容是不是在学习。</summary>
    public bool AutoStudyClassify { get; set; } = true;

    /// <summary>允许远程连接本机的来源 IP/CIDR（逗号分隔）；留空时默认只允许局域网 + Tailscale（100.64.0.0/10）。</summary>
    public string RemoteAllowedIps { get; set; } = string.Empty;

    /// <summary>是否允许远程桌面从公网任意 IP 访问；默认 false（只允许局域网 + Tailscale 内网）。</summary>
    public bool AllowPublicRemoteAccess { get; set; }

    public string CurrentStateId { get; set; } = "daily";
    public List<StateDefinition> CustomStates { get; set; } = new();

    /// <summary>用户点过“不再提醒”的建议键；持久化，重启后也不会再问。</summary>
    public List<string> DismissedSuggestionKeys { get; set; } = new();

    /// <summary>已被用户关闭过、之后不再建议关闭的进程名（有些服务会自愈重启，反复关没意义）。</summary>
    public List<string> SuppressedCloseApps { get; set; } = new();

    /// <summary>已经提示过的候选状态名，避免每 30 分钟重复弹同一条。</summary>
    public List<string> SuggestedCandidateNames { get; set; } = new();

    public List<string> GamingProcesses { get; set; } = new()
    {
        "cs2", "dota2", "valorant", "valorant-win64-shipping", "leagueclient", "league of legends",
        "genshinimpact", "starrail", "zenlesszonezero", "eldenring", "sekiro", "armoredcore6",
        "gta5", "rdr2", "cyberpunk2077", "witcher3", "bg3", "baldursgate3", "hogwartslegacy",
        "forzahorizon5", "fh5", "r5apex", "destiny2", "warframe", "worldofwarcraft", "wow",
        "ffxiv_dx11", "ffxiv", "minecraft", "javaw", "terraria", "stardew valley", "hollow_knight",
        "blackmythwukong", "wutheringwaves", "palworld", "helldivers2", "overwatch", "cod",
        "rainbowsix", "r6", "pubg", "apex", "thefinals", "marvelrivals"
    };

    public static IReadOnlyList<StateDefinition> BuiltInStates { get; } = new[]
    {
        new StateDefinition(
            "daily", "日常", "默认状态：不主动调整电源和通知",
            new List<ButlerAction>()),
        new StateDefinition(
            "game", "游戏", "高性能电源、关闭通知、释放显存",
            new List<ButlerAction>
            {
                new("set_system", "power_plan=high_performance"),
                new("set_system", "notifications=off")
            }),
        new StateDefinition(
            "study", "学习", "关闭通知、均衡电源，减少打扰",
            new List<ButlerAction>
            {
                new("set_system", "notifications=off"),
                new("set_system", "power_plan=balanced")
            }),
        new StateDefinition(
            "work", "工作", "恢复通知、均衡电源",
            new List<ButlerAction>
            {
                new("set_system", "notifications=on"),
                new("set_system", "power_plan=balanced")
            }),
        new StateDefinition(
            "server", "服务器", "保持常亮，开启远程桌面/SSH，供远程连接与操控",
            new List<ButlerAction>
            {
                new("set_system", "notifications=off"),
                new("set_system", "remote_access=on")
            }),
        new StateDefinition(
            "rest", "休息", "省电模式、关闭通知",
            new List<ButlerAction>
            {
                new("set_system", "power_plan=power_saver"),
                new("set_system", "notifications=off")
            })
    };
}
