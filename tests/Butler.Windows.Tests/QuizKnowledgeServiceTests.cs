using System.Text.Json;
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
}
