using System.Text.Json;
using Butler.Core.Abstractions;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services;

public enum LearningEventKind
{
    Stuck,
    VideoFinished
}

public sealed record LearningEvent(
    LearningEventKind Kind,
    string AppName,
    string WindowTitle);

public sealed record Quiz(
    string Question,
    IReadOnlyList<string> Options,
    int? AnswerIndex,
    string? Explanation)
{
    public bool IsMultipleChoice => Options.Count >= 2 && AnswerIndex is not null;
}

/// <summary>学习状态特殊交互：刷题卡住提示 + 视频看完自测；LLM 不可用时都有规则兜底。</summary>
public sealed class LearningAssistant
{
    private static readonly TimeSpan StuckIdle = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StuckDwell = TimeSpan.FromMinutes(8);
    private static readonly TimeSpan StuckCooldown = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan VideoDwell = TimeSpan.FromMinutes(10);

    private readonly ILLMProvider _llm;
    private readonly ILLMProvider? _strongLlm;
    private readonly IAppLog? _log;
    private ForegroundCategory _category = ForegroundCategory.Unknown;
    private DateTimeOffset _categorySince;
    private DateTimeOffset _lastStuckAt = DateTimeOffset.MinValue;
    private bool _stuckRaised;
    private string _title = string.Empty;

    public LearningAssistant(ILLMProvider llm, ILLMProvider? strongLlm = null, IAppLog? log = null)
    {
        _llm = llm;
        _strongLlm = strongLlm;
        _log = log;
    }

    public IReadOnlyList<LearningEvent> Observe(
        DateTimeOffset now,
        ForegroundInfo foreground,
        TimeSpan idle)
    {
        var classification = ForegroundAppClassifier.Classify(
            foreground.ProcessName, foreground.WindowTitle);
        var result = new List<LearningEvent>();

        if (classification.Category != _category)
        {
            if (_category == ForegroundCategory.VideoLearning
                && now - _categorySince >= VideoDwell)
            {
                result.Add(new LearningEvent(
                    LearningEventKind.VideoFinished,
                    ForegroundAppClassifier.Normalize(foreground.ProcessName),
                    _title));
            }

            _category = classification.Category;
            _categorySince = now;
            _stuckRaised = false;
            _title = foreground.WindowTitle;
        }
        else if (!string.IsNullOrWhiteSpace(foreground.WindowTitle))
        {
            _title = foreground.WindowTitle;
        }

        if (idle < TimeSpan.FromMinutes(1))
            _stuckRaised = false;

        var isStudyWork = classification.Category
            is ForegroundCategory.AlgorithmPractice or ForegroundCategory.CodeEditor;

        if (isStudyWork
            && idle >= StuckIdle
            && now - _categorySince >= StuckDwell
            && !_stuckRaised
            && now - _lastStuckAt >= StuckCooldown)
        {
            _stuckRaised = true;
            _lastStuckAt = now;
            result.Add(new LearningEvent(
                LearningEventKind.Stuck,
                ForegroundAppClassifier.Normalize(foreground.ProcessName),
                foreground.WindowTitle));
        }

        return result;
    }

    public async Task<string> GenerateHintAsync(string windowTitle, CancellationToken ct = default)
    {
        var user = string.IsNullOrWhiteSpace(windowTitle)
            ? "用户正在刷题或写代码，卡住了。给一个不直接给答案的思路提示。"
            : $"用户正在看：{windowTitle}。他卡住了，给一个不直接给答案的思路提示。";

        var content = await SafeCompleteAsync(
            "你是学习助手。用 2-3 句中文给思路提示，不直接给答案。" +
            "只输出 JSON：{\"hint\":\"...\"}", user, ct);

        if (!string.IsNullOrWhiteSpace(content))
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.TryGetProperty("hint", out var hint)
                    && hint.GetString() is { Length: > 0 } text)
                    return text.Trim();
            }
            catch
            {
                // 模型偶尔不按 JSON 返回，直接兜底。
            }
        }

        return "先把已知条件列出来，写一个最笨的暴力解跑通，再观察哪些步骤在重复——优化的入口通常就在那里。";
    }

    public bool IsGeneratingQuiz { get; private set; }

    /// <summary>最近一次出题来源：local / strong；失败为 null。</summary>
    public string? LastQuizSource { get; private set; }

    public async Task<Quiz?> GenerateQuizAsync(string windowTitle, CancellationToken ct = default)
    {
        LastQuizSource = null;
        var user = string.IsNullOrWhiteSpace(windowTitle)
            ? "用户刚看完一段学习视频，出 1 道基础自测题考考他。"
            : $"用户刚看完视频：{windowTitle}。出 1 道基础自测题（4 个选项，答案唯一）。";

        const string system =
            "你是学习助手。只输出 JSON：{\"question\":\"...\",\"options\":[\"A\",\"B\",\"C\",\"D\"]," +
            "\"answerIndex\":0,\"explanation\":\"...\"}。题目必须考查视频所属学科的知识点（如编程、数据库、网络、操作系统），" +
            "绝对不要出关于浏览器、播放器、标签页、刷新页面、界面操作这类水题。" +
            "如果从标题判断不出学科内容，输出 {\"question\":null}。";

        var quiz = ParseQuiz(await SafeCompleteAsync(system, user, ct));
        if (quiz is not null)
        {
            LastQuizSource = "local";
            return quiz;
        }

        // 本地模型生成了无效/水题时，用 DeepSeek 再试一次。
        if (_strongLlm is not null)
        {
            _log?.Info($"本地模型出题无效，改用 DeepSeek 重试（标题：{windowTitle}）");
            try
            {
                quiz = ParseQuiz(await _strongLlm.CompleteAsync(system, user, ct));
                if (quiz is not null)
                {
                    LastQuizSource = "strong";
                    return quiz;
                }

                // 标题里没有学科关键词时 DeepSeek 会按约定返回 question:null；
                // 这里再要一道通用计算机基础题兜底，避免完全失败。
                const string genericSystem =
                    "你是学习助手。只输出 json：{\"question\":\"...\",\"options\":[\"A\",\"B\",\"C\",\"D\"]," +
                    "\"answerIndex\":0,\"explanation\":\"...\"}。出 1 道计算机基础选择题" +
                    "（数据结构、操作系统、网络、数据库任选），不要出播放器/浏览器/界面操作类题目。";
                const string genericUser = "现在出一道计算机基础选择题，4 个选项，答案唯一。";
                quiz = ParseQuiz(await _strongLlm.CompleteAsync(genericSystem, genericUser, ct));
                if (quiz is not null)
                {
                    LastQuizSource = "strong";
                    return quiz;
                }

                _log?.Warn("DeepSeek 两次出题都没有返回有效 JSON");
            }
            catch (Exception ex)
            {
                _log?.Warn($"DeepSeek 出题失败：{ex.Message}");
                return null;
            }
        }

        return null;
    }

    private static Quiz? ParseQuiz(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        content = content.Trim();
        if (content.StartsWith("```", StringComparison.Ordinal))
            content = System.Text.RegularExpressions.Regex.Replace(
                content, "^```[a-zA-Z]*\\s*|```$", string.Empty).Trim();

        var start = content.IndexOf('{');
        var end = content.LastIndexOf('}');
        if (start >= 0 && end > start)
            content = content[start..(end + 1)];

        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            var question = root.TryGetProperty("question", out var q) ? q.GetString() : null;
            var options = new List<string>();
            if (root.TryGetProperty("options", out var array) && array.ValueKind == JsonValueKind.Array)
                options.AddRange(array.EnumerateArray()
                    .Select(x => x.GetString())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Cast<string>());

            int? answer = null;
            if (root.TryGetProperty("answerIndex", out var a) && a.TryGetInt32(out var index)
                && index >= 0 && index < options.Count)
                answer = index;

            var explanation = root.TryGetProperty("explanation", out var e)
                ? e.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(question)
                && options.Count >= 2
                && !QuizKnowledgeService.IsMetaQuestion(question + " " + string.Join(" ", options)))
            {
                return new Quiz(question.Trim(), options, answer, explanation);
            }
        }
        catch
        {
            // 解析失败按无效处理。
        }

        return null;
    }

    public void Reset()
    {
        _category = ForegroundCategory.Unknown;
        _categorySince = default;
        _stuckRaised = false;
        _title = string.Empty;
    }

    private async Task<string?> SafeCompleteAsync(string system, string user, CancellationToken ct)
    {
        try
        {
            return await _llm.CompleteAsync(system, user, ct);
        }
        catch
        {
            return null;
        }
    }
}
