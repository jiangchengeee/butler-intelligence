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
    private static readonly TimeSpan VideoDwell = TimeSpan.FromMinutes(15);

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

    /// <summary>刚答过题/刚出过题：重新计视频停留时间，避免一答完又触发“看了一会儿”。</summary>
    public void ResetVideoDwell(DateTimeOffset now)
    {
        if (_category == ForegroundCategory.VideoLearning)
            _categorySince = now;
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
        var topic = string.IsNullOrWhiteSpace(windowTitle) ? "（未提供标题）" : windowTitle.Trim();
        var user =
            $"用户正在学习的内容：{topic}。\n" +
            "请围绕这个内容出 1 道基础选择题（4 个选项，答案唯一），考查其中的知识点；" +
            "标题里若只有课程名/章节名，就根据其中的学科关键词（如 C++、MySQL、网络、操作系统）出题。" +
            "如果完全判断不出学科内容，输出 {\"question\":null}。";

        const string system =
            "你是学习助手。只输出 JSON：{\"question\":\"...\",\"options\":[\"A\",\"B\",\"C\",\"D\"]," +
            "\"answerIndex\":0,\"explanation\":\"...\"}。题目必须与给定学习内容直接相关，" +
            "绝对不要出关于浏览器、播放器、标签页、刷新页面、界面操作、资料本身、目录、章节、阅读方式这类水题。" +
            "如果判断不出学科内容，输出 {\"question\":null}。";

        var quiz = ParseQuiz(await SafeCompleteAsync(system, user, ct));
        if (quiz is not null)
        {
            LastQuizSource = "local";
            return quiz;
        }

        // 本地模型生成了无效/水题时，用 DeepSeek 再试一次（仍要求与学习内容相关）。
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

                _log?.Warn("DeepSeek 也没能围绕当前学习内容出题，放弃本次出题");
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
                var reviewed = new Quiz(question.Trim(), options, answer, explanation);
                if (!QuizReviewService.IsAcceptable(
                        new KnowledgeQuestion(reviewed.Question, reviewed.Options,
                            reviewed.AnswerIndex, reviewed.Explanation)))
                    return null;

                return reviewed;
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
