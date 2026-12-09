using Butler.Core.Infrastructure;
using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class LearningAssistantTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 20, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void StuckOnAlgorithmSite_TriggersAfterDwellAndIdle()
    {
        var assistant = new LearningAssistant(new NullLLMProvider());
        var foreground = new ForegroundInfo("chrome", "1. 两数之和 - 力扣");

        assistant.Observe(T0, foreground, TimeSpan.Zero);
        var events = assistant.Observe(T0.AddMinutes(9), foreground, TimeSpan.FromMinutes(4));

        var stuck = Assert.Single(events);
        Assert.Equal(LearningEventKind.Stuck, stuck.Kind);
    }

    [Fact]
    public void ActiveUser_DoesNotTriggerStuck()
    {
        var assistant = new LearningAssistant(new NullLLMProvider());
        var foreground = new ForegroundInfo("code", "solution.cs - Visual Studio Code");

        assistant.Observe(T0, foreground, TimeSpan.Zero);
        var events = assistant.Observe(T0.AddMinutes(20), foreground, TimeSpan.Zero);

        Assert.Empty(events);
    }

    [Fact]
    public void Stuck_RespectsCooldown()
    {
        var assistant = new LearningAssistant(new NullLLMProvider());
        var foreground = new ForegroundInfo("chrome", "LeetCode 15");

        assistant.Observe(T0, foreground, TimeSpan.Zero);
        Assert.Single(assistant.Observe(T0.AddMinutes(9), foreground, TimeSpan.FromMinutes(4)));
        Assert.Empty(assistant.Observe(T0.AddMinutes(12), foreground, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void LeavingVideoAfterTenMinutes_RaisesQuiz()
    {
        var assistant = new LearningAssistant(new NullLLMProvider());

        assistant.Observe(T0, new ForegroundInfo("bilibili", "线性代数 第 1 讲"), TimeSpan.Zero);
        var events = assistant.Observe(
            T0.AddMinutes(11),
            new ForegroundInfo("chrome", "GitHub"),
            TimeSpan.Zero);

        var quiz = Assert.Single(events);
        Assert.Equal(LearningEventKind.VideoFinished, quiz.Kind);
    }

    [Fact]
    public async Task Hint_FallsBackToRule_WhenLlmUnavailable()
    {
        var assistant = new LearningAssistant(new NullLLMProvider());

        var hint = await assistant.GenerateHintAsync("两数之和");

        Assert.False(string.IsNullOrWhiteSpace(hint));
        Assert.Contains("暴力", hint);
    }

    [Fact]
    public async Task Quiz_FallsBackToOpenQuestion_WhenLlmUnavailable()
    {
        var assistant = new LearningAssistant(new NullLLMProvider());

        var quiz = await assistant.GenerateQuizAsync("线性代数");

        Assert.False(quiz.IsMultipleChoice);
        Assert.Contains("概括", quiz.Question);
    }
}
