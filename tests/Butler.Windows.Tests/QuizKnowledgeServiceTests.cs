using System.Text.Json;
using Butler.Core.Abstractions;
using Butler.Core.Infrastructure;
using Butler.Windows.Infrastructure;
using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class QuizKnowledgeServiceTests
{
    private static string CreateBank(params (string Title, string Question)[] sources)
    {
        var dir = TestPaths.NewDir("quiz");
        var path = Path.Combine(dir, "knowledge.json");
        var list = sources.Select(s => new
        {
            Url = "https://example.com/" + Guid.NewGuid().ToString("N"),
            Title = s.Title,
            FetchedAt = DateTimeOffset.Now,
            Questions = new[]
            {
                new
                {
                    Question = s.Question,
                    Options = new[] { "A", "B", "C", "D" },
                    AnswerIndex = 0,
                    Explanation = "解析"
                }
            }
        });
        File.WriteAllText(path, JsonSerializer.Serialize(list));
        return path;
    }

    [Fact]
    public void DatabaseCourse_PicksDatabaseQuestion_NotCpp()
    {
        var path = CreateBank(
            ("C++面试题 | 小林coding", "关于指针和引用的区别"),
            ("MySQL 面试题", "InnoDB 的索引结构是什么"),
            ("数据库原理", "事务的隔离级别有哪些"));

        var service = new QuizKnowledgeService(
            new NullLLMProvider(), NullAppLog.Instance, path);

        var question = service.PickForContext("华为云数据库课程 - Google Chrome");
        Assert.NotNull(question);
        Assert.DoesNotContain("指针", question!.Question);
        Assert.DoesNotContain("C++", question.Question);
    }

    [Fact]
    public void CppCourse_PicksCppQuestion()
    {
        var path = CreateBank(
            ("C++面试题 | 小林coding", "关于指针和引用的区别"),
            ("MySQL 面试题", "InnoDB 的索引结构是什么"));

        var service = new QuizKnowledgeService(
            new NullLLMProvider(), NullAppLog.Instance, path);

        var question = service.PickForContext("黑马程序员 C++ 课程");
        Assert.NotNull(question);
        Assert.Contains("指针", question!.Question);
    }

    [Fact]
    public void UnknownTopic_DoesNotPickRandom()
    {
        var path = CreateBank(("C++面试题", "关于指针和引用的区别"));

        var service = new QuizKnowledgeService(
            new NullLLMProvider(), NullAppLog.Instance, path);

        Assert.Null(service.PickForContext("华为云课程"));
    }

    [Fact]
    public void DatabaseContext_MatchesMySqlSource()
    {
        var path = CreateBank(("MySQL 面试题", "InnoDB 的索引结构是什么"));

        var service = new QuizKnowledgeService(
            new NullLLMProvider(), NullAppLog.Instance, path);

        var question = service.PickForContext("华为云 数据库 课程");
        Assert.NotNull(question);
        Assert.Contains("索引", question!.Question);
    }

    [Fact]
    public void DifferentSubtopic_DoesNotPickUnrelatedQuestion()
    {
        var path = CreateBank(("C++面试题 | 小林coding", "关于值传递、指针传递和引用传递的区别"));

        var service = new QuizKnowledgeService(
            new NullLLMProvider(), NullAppLog.Instance, path);

        // 学「多态」时，题库只有指针题，应返回 null（交给模型按标题现出），而不是拿指针题凑数。
        Assert.Null(service.PickForContext("C++ 多态 - 哔哩哔哩"));
    }

    [Fact]
    public void MatchingSubtopic_PicksRelevantQuestion()
    {
        var path = CreateBank(("C++面试题 | 小林coding", "关于值传递、指针传递和引用传递的区别"));

        var service = new QuizKnowledgeService(
            new NullLLMProvider(), NullAppLog.Instance, path);

        var question = service.PickForContext("C++ 指针与引用 - 哔哩哔哩");
        Assert.NotNull(question);
        Assert.Contains("指针", question!.Question);
    }

    [Fact]
    public void DuplicateQuestionsAcrossSources_AreDedupedOnLoad()
    {
        var path = CreateBank(
            ("C++面试题 | 小林coding", "关于指针和引用的区别"),
            ("另一份 C++ 题", "关于指针和引用的区别"));

        var service = new QuizKnowledgeService(
            new NullLLMProvider(), NullAppLog.Instance, path);

        var total = service.Sources.Sum(s => s.Questions.Count);
        Assert.Equal(1, total);
    }

    [Fact]
    public void AnsweredQuestion_IsNotRepeatedWithinCooldown()
    {
        var path = CreateBank(("C++面试题 | 小林coding", "关于指针和引用的区别"));

        var service = new QuizKnowledgeService(
            new NullLLMProvider(), NullAppLog.Instance, path);

        var question = service.PickForContext("C++ 指针");
        Assert.NotNull(question);

        service.RecordResult(question!, correct: false);
        Assert.Null(service.PickForContext("C++ 指针"));
    }

    [Fact]
    public async Task UnknownTitle_UsesModelToMatchSource()
    {
        var path = CreateBank(
            ("C++面试题", "关于指针和引用的区别"),
            ("MySQL 面试题", "InnoDB 的索引结构是什么"));

        var llm = new StubLlm(user => user.Contains("MySQL")
            ? "{\"sourceIndex\":1}"
            : "{\"sourceIndex\":null}");

        var service = new QuizKnowledgeService(llm, NullAppLog.Instance, path);
        var question = await service.PickForContextAsync("华为云 数据库 课程");

        Assert.NotNull(question);
        Assert.Contains("索引", question!.Question);
    }

    [Fact]
    public async Task ModelSaysNoMatch_ReturnsNull()
    {
        var path = CreateBank(("C++面试题", "关于指针和引用的区别"));

        var llm = new StubLlm(_ => "{\"sourceIndex\":null}");
        var service = new QuizKnowledgeService(llm, NullAppLog.Instance, path);

        Assert.Null(await service.PickForContextAsync("华为云 数据库 课程"));
    }

    [Theory]
    [InlineData("封装socket客户端_哔哩哔哩_bilibili - Google Chrome")]
    [InlineData("多线程并发编程 - 抖音精选")]
    [InlineData("epoll 深入讲解")]
    public void SocketAndConcurrencyVideos_AreRecognizedAsStudyTopics(string title)
    {
        Assert.True(QuizKnowledgeService.HasKnownTopic(title));
    }

    [Theory]
    [InlineData("异环 - 抖音")]
    [InlineData("抖音精选电脑版 - 抖音旗下优质视频平台")]
    public void EntertainmentTitles_AreNotStudyTopics(string title)
    {
        Assert.False(QuizKnowledgeService.HasKnownTopic(title));
    }

    private sealed class StubLlm : ILLMProvider
    {
        private readonly Func<string, string> _responder;

        public StubLlm(Func<string, string> responder) => _responder = responder;

        public Task<string?> CompleteAsync(string system, string user, CancellationToken ct) =>
            Task.FromResult<string?>(_responder(user));
    }
}
