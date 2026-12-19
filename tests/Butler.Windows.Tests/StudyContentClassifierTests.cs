using Butler.Core.Abstractions;
using Butler.Windows.Infrastructure;
using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class StudyContentClassifierTests
{
    private sealed class StubLlm : ILLMProvider
    {
        private readonly Func<string, string> _reply;

        public StubLlm(Func<string, string> reply) => _reply = reply;

        public int Calls { get; private set; }

        public Task<string?> CompleteAsync(string system, string user, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<string?>(_reply(user));
        }
    }

    [Fact]
    public async Task RecognizesUnknownStudyContent()
    {
        var llm = new StubLlm(_ => "{\"study\":true,\"topic\":\"网络编程\",\"summary\":\"封装socket客户端（网络编程）\"," +
                                  "\"keywords\":[\"socket\",\"TCP\"]}");
        var classifier = new StudyContentClassifier(llm, null, NullAppLog.Instance);

        var result = await classifier.ClassifyAsync("封装socket客户端_哔哩哔哩 - Google Chrome");

        Assert.True(result.IsStudy);
        Assert.Contains("网络编程", result.Topic);
        Assert.Contains("socket", result.Keywords);
    }

    [Fact]
    public async Task EntertainmentIsNotStudy()
    {
        var llm = new StubLlm(_ => "{\"study\":false}");
        var classifier = new StudyContentClassifier(llm, null, NullAppLog.Instance);

        var result = await classifier.ClassifyAsync("异环 - 抖音");

        Assert.False(result.IsStudy);
    }

    [Fact]
    public async Task ResultIsCachedPerTitle()
    {
        var llm = new StubLlm(_ => "{\"study\":false}");
        var classifier = new StudyContentClassifier(llm, null, NullAppLog.Instance);

        await classifier.ClassifyAsync("随便一个标题");
        await classifier.ClassifyAsync("随便一个标题");

        Assert.Equal(1, llm.Calls);
    }

    [Fact]
    public async Task GarbageReplyIsNotStudyAndDoesNotThrow()
    {
        var llm = new StubLlm(_ => "not json at all");
        var classifier = new StudyContentClassifier(llm, null, NullAppLog.Instance);

        var result = await classifier.ClassifyAsync("某个标题");

        Assert.False(result.IsStudy);
    }
}
