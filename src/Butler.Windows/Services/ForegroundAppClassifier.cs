namespace Butler.Windows.Services;

public enum ForegroundCategory
{
    Unknown,
    Browser,
    AlgorithmPractice,
    CodeEditor,
    VideoLearning,
    Game
}

public sealed record AppClassification(ForegroundCategory Category, string DisplayName);

/// <summary>把前台程序 + 窗口标题归类，供学习状态交互（刷题卡住、视频提问）使用。</summary>
public static class ForegroundAppClassifier
{
    private static readonly HashSet<string> Editors = new(StringComparer.OrdinalIgnoreCase)
    {
        "code", "code - insiders", "cursor", "devenv", "idea64", "pycharm64", "rider64",
        "clion64", "webstorm64", "goland64", "sublime_text", "notepad++", "vim", "nvim", "emacs"
    };

    private static readonly HashSet<string> VideoApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "bilibili", "哔哩哔哩", "youtube", "potplayermini64", "vlc", "mpv"
    };

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "360se", "360chrome"
    };

    private static readonly string[] AlgorithmKeywords =
    {
        "leetcode", "力扣", "洛谷", "luogu", "codeforces", "atcoder", "牛客", "nowcoder",
        "hackerrank", "codewars", "acwing", "蓝桥"
    };

    private static readonly string[] VideoKeywords =
    {
        "bilibili", "哔哩哔哩", "youtube", "公开课", "课程", "教程", "lecture", "course"
    };

    public static AppClassification Classify(string? processName, string? windowTitle)
    {
        var process = Normalize(processName);
        var title = windowTitle ?? string.Empty;

        if (ContainsAny(title, AlgorithmKeywords))
            return new(ForegroundCategory.AlgorithmPractice, "刷题");

        if (VideoApps.Contains(process) || ContainsAny(title, VideoKeywords))
            return new(ForegroundCategory.VideoLearning, "视频学习");

        if (Editors.Contains(process))
            return new(ForegroundCategory.CodeEditor, "写代码");

        if (Browsers.Contains(process))
            return new(ForegroundCategory.Browser, "浏览网页");

        return new(ForegroundCategory.Unknown, process);
    }

    public static string Normalize(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return "未知程序";

        var name = processName.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? name[..^4]
            : name;
    }

    private static bool ContainsAny(string text, IEnumerable<string> keywords) =>
        keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
}
