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
    public void LeavingVideoAfterFifteenMinutes_RaisesQuiz()
    {
        var assistant = new LearningAssistant(new NullLLMProvider());

        assistant.Observe(T0, new ForegroundInfo("bilibili", "线性代数 第 1 讲"), TimeSpan.Zero);
        var events = assistant.Observe(
            T0.AddMinutes(16),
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
    public async Task Quiz_ReturnsNull_WhenLlmUnavailable()
    {
        var assistant = new LearningAssistant(new NullLLMProvider());

        var quiz = await assistant.GenerateQuizAsync("线性代数");

        Assert.Null(quiz);
    }

    [Fact]
    public async Task Quiz_RejectsMetaQuestionAboutBrowser()
    {
        var llm = new StubLlm(
            "{\"question\":\"观看在线课程视频时，若想确认当前播放的是哪门课程，最可靠的做法是？\"," +
            "\"options\":[\"查看浏览器标签页\",\"猜\",\"刷新\",\"关闭浏览器\"],\"answerIndex\":0,\"explanation\":\"x\"}");
        var assistant = new LearningAssistant(llm);

        var quiz = await assistant.GenerateQuizAsync("华为云 观看课程");

        Assert.Null(quiz);
    }

    [Fact]
    public async Task Quiz_AcceptsRealKnowledgeQuestion()
    {
        var llm = new StubLlm(
            "{\"question\":\"在 TCP 三次握手中，客户端发送的第二个报文段包含什么标志位？\"," +
            "\"options\":[\"SYN\",\"SYN+ACK\",\"ACK\",\"FIN\"],\"answerIndex\":1,\"explanation\":\"服务端回 SYN+ACK\"}");
        var assistant = new LearningAssistant(llm);

        var quiz = await assistant.GenerateQuizAsync("计算机网络 课程");

        Assert.NotNull(quiz);
        Assert.True(quiz!.IsMultipleChoice);
        Assert.Contains("TCP", quiz.Question);
    }

    [Fact]
    public async Task Quiz_FallsBackToStrongModel_WhenLocalReturnsGarbage()
    {
        var local = new StubLlm(
            "{\"question\":\"观看在线课程视频时，如何确认当前播放的是哪门课程？\"," +
            "\"options\":[\"看浏览器标签页\",\"猜\",\"刷新\",\"关闭浏览器\"],\"answerIndex\":0,\"explanation\":\"x\"}");
        var strong = new StubLlm(
            "{\"question\":\"B+ 树索引相比 B 树的主要优势是什么？\"," +
            "\"options\":[\"范围查询更高效\",\"更省磁盘\",\"不需要分裂\",\"不支持聚簇\"],\"answerIndex\":0,\"explanation\":\"叶子节点链表\"}");

        var assistant = new LearningAssistant(local, strong);
        var quiz = await assistant.GenerateQuizAsync("华为云 数据库 课程");

        Assert.NotNull(quiz);
        Assert.Contains("B+ 树", quiz!.Question);
    }

    private sealed class StubLlm : Butler.Core.Abstractions.ILLMProvider
    {
        private readonly string _reply;

        public StubLlm(string reply) => _reply = reply;

        public Task<string?> CompleteAsync(string system, string user, CancellationToken ct) =>
            Task.FromResult<string?>(_reply);
    }
}
