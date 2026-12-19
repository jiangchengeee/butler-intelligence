using System.Text.Json;
using System.Text.RegularExpressions;
using Butler.Core.Abstractions;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services;

public sealed record StudyClassification(
    bool IsStudy,
    string Topic,
    string Summary,
    IReadOnlyList<string> Keywords)
{
    public static readonly StudyClassification NotStudy =
        new(false, string.Empty, string.Empty, Array.Empty<string>());
}

/// <summary>
/// 判断当前窗口标题是不是学习内容，并提取学科/关键词。
/// 关键词表只做快速通道，认不出来的交给模型判断，避免每换一个学科就要加词。
/// </summary>
public sealed class StudyContentClassifier
{
    private readonly ILLMProvider _llm;
    private readonly ILLMProvider? _strongLlm;
    private readonly IAppLog _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTimeOffset At, StudyClassification Result)> _cache = new();

    public StudyContentClassifier(ILLMProvider llm, ILLMProvider? strongLlm, IAppLog log)
    {
        _llm = llm;
        _strongLlm = strongLlm;
        _log = log;
    }

    private static readonly Regex BrowserSuffix = new(
        @"\s*[-–—_]\s*(Google Chrome|Microsoft Edge|Mozilla Firefox|Brave|Opera|Vivaldi)\s*$",
        RegexOptions.IgnoreCase);

    public async Task<StudyClassification> ClassifyAsync(
        string? title, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title))
            return StudyClassification.NotStudy;

        var clean = BrowserSuffix.Replace(title, string.Empty).Trim();
        if (clean.Length < 2)
            return StudyClassification.NotStudy;

        lock (_gate)
        {
            if (_cache.TryGetValue(clean, out var cached)
                && DateTimeOffset.UtcNow - cached.At < TimeSpan.FromMinutes(30))
                return cached.Result;
        }

        const string system =
            "你是学习内容识别助手。根据当前前台窗口标题，判断用户是否在学习技术/学科内容" +
            "（编程、数据库、网络、操作系统、算法、AI、数学等），并提取主题。" +
            "只输出 json：{\"study\":true,\"topic\":\"网络编程\",\"summary\":\"封装socket客户端（网络编程）\"," +
            "\"keywords\":[\"socket\",\"TCP\",\"网络编程\"]}。" +
            "如果是娱乐视频、游戏、社交、购物、新闻、聊天、平台首页等与学习无关，输出 {\"study\":false}。" +
            "不确定时输出 {\"study\":false}，不要猜。";
        var user = $"当前窗口标题：{clean}";

        StudyClassification result;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));

        var primary = await TryClassifyAsync(_llm, system, user, timeout.Token);
        if (primary is not null)
        {
            result = primary;
        }
        else
        {
            var strong = _strongLlm is null
                ? null
                : await TryClassifyAsync(_strongLlm, system, user, timeout.Token);
            result = strong ?? StudyClassification.NotStudy;
        }

        lock (_gate)
            _cache[clean] = (DateTimeOffset.UtcNow, result);

        if (result.IsStudy)
            _log.Info($"模型识别为学习内容：{clean} → {result.Summary}（关键词：{string.Join("、", result.Keywords)}）");

        return result;
    }

    private async Task<StudyClassification?> TryClassifyAsync(
        ILLMProvider provider, string system, string user, CancellationToken ct)
    {
        try
        {
            var raw = await provider.CompleteAsync(system, user, ct);
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            raw = raw.Trim();
            if (raw.StartsWith("```", StringComparison.Ordinal))
                raw = Regex.Replace(raw, "^```[a-zA-Z]*\\s*|```$", string.Empty).Trim();

            var start = raw.IndexOf('{');
            var end = raw.LastIndexOf('}');
            if (start < 0 || end <= start)
                return null;

            using var doc = JsonDocument.Parse(raw[start..(end + 1)]);
            var root = doc.RootElement;
            var study = root.TryGetProperty("study", out var s) && s.ValueKind == JsonValueKind.True;
            if (!study)
                return StudyClassification.NotStudy;

            var topic = root.TryGetProperty("topic", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            var summary = root.TryGetProperty("summary", out var sm) ? sm.GetString() ?? string.Empty : string.Empty;
            var keywords = new List<string>();
            if (root.TryGetProperty("keywords", out var kw) && kw.ValueKind == JsonValueKind.Array)
            {
                keywords.AddRange(kw.EnumerateArray()
                    .Select(x => x.GetString())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Cast<string>());
            }

            return new StudyClassification(true, topic.Trim(), summary.Trim(), keywords);
        }
        catch (Exception ex)
        {
            _log.Warn($"学习内容识别失败：{ex.Message}");
            return null;
        }
    }
}
