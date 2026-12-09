namespace Butler.Windows.Services;

/// <summary>游戏识别：默认按常见游戏进程名，可在 settings.json 的 GamingProcesses 里追加。</summary>
public sealed class GamingDetector
{
    private readonly HashSet<string> _games;

    public GamingDetector(IEnumerable<string> processNames)
    {
        _games = new HashSet<string>(
            processNames.Select(ForegroundAppClassifier.Normalize),
            StringComparer.OrdinalIgnoreCase);
    }

    public bool IsGaming(string? processName, string? windowTitle = null)
    {
        var name = ForegroundAppClassifier.Normalize(processName);

        // 少数游戏进程名被通用运行时占用（如 javaw），先用标题兜底。
        if (name is "javaw" or "java")
        {
            var title = windowTitle ?? string.Empty;
            return title.Contains("Minecraft", StringComparison.OrdinalIgnoreCase)
                   || title.Contains("我的世界", StringComparison.OrdinalIgnoreCase);
        }

        return _games.Contains(name);
    }

    public IReadOnlyCollection<string> KnownGames => _games;
}
