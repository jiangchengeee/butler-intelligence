using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class QuizReviewServiceTests
{
    private static KnowledgeQuestion Q(string question) =>
        new(question, new[] { "A选项", "B选项", "C选项", "D选项" }, 0, "解析说明");

    [Theory]
    [InlineData("资料中建议的阅读方式是什么？")]
    [InlineData("本书适合哪些读者？")]
    [InlineData("这个训练营怎么报名？")]
    [InlineData("下列目录中哪一章讲索引？")]
    [InlineData("观看课程时如何确认当前是哪门课？")]
    [InlineData("关于《图解MySQL》的内容特点，以下描述正确的是？")]
    [InlineData("这本图解MySQL只包含基础篇内容吗？")]
    public void MetaQuestion_IsRejected(string question)
    {
        Assert.False(QuizReviewService.IsAcceptable(Q(question)));
    }

    [Theory]
    [InlineData("在 TCP 三次握手中，客户端发送的第二个报文段包含什么标志位？")]
    [InlineData("关于值传递、指针传递和引用传递，下列说法正确的是？")]
    [InlineData("InnoDB 的 B+ 树索引为什么适合范围查询？")]
    [InlineData("Linux 中查看目录大小的命令是什么？")]
    [InlineData("Git 提交时作者信息从哪里读取？")]
    public void TechnicalQuestion_IsAccepted(string question)
    {
        Assert.True(QuizReviewService.IsAcceptable(Q(question)));
    }

    [Fact]
    public void IncompleteQuestion_IsRejected()
    {
        var noOptions = new KnowledgeQuestion("关于进程调度，下列说法正确的是？",
            Array.Empty<string>(), null, null);
        Assert.False(QuizReviewService.IsAcceptable(noOptions));
    }
}
