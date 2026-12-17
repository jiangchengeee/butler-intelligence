using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class ProcessDescriberTests
{
    [Fact]
    public void Explorer_IsDescribedWithPathAndMemory()
    {
        var text = ProcessDescriber.Describe("explorer");
        Assert.Contains("进程说明", text);
        Assert.True(text.Contains("MB") || text.Contains("没有在运行"));
    }

    [Fact]
    public void KspdfOcrWorker_IsKnownWpsHelper()
    {
        var text = ProcessDescriber.Describe("kspdfocrworker");
        Assert.Contains("WPS", text);
    }

    [Fact]
    public void ProtectedNames_IncludeOllamaAndWpsHelpers()
    {
        Assert.Contains("ollama", ResourceReclaimer.ProtectedNames);
        Assert.Contains("kspdfocrworker", ResourceReclaimer.ProtectedNames);
        Assert.Contains("l-connect-service", ResourceReclaimer.ProtectedNames);
    }

    [Fact]
    public void UnknownName_ReturnsFriendlyText()
    {
        Assert.Contains("进程说明", ProcessDescriber.Describe("no-such-process-xyz"));
    }
}
