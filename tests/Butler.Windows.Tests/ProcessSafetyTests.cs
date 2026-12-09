using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class ProcessSafetyTests
{
    [Fact]
    public void AncestorChain_IsDetected()
    {
        var ancestors = ProcessSafety.AncestorProcessIds;

        Assert.NotEmpty(ancestors);
        Assert.DoesNotContain(Environment.ProcessId, ancestors);
    }

    [Fact]
    public void IsAncestor_ReturnsFalseForOwnProcess()
    {
        Assert.False(ProcessSafety.IsAncestor(Environment.ProcessId));
    }

    [Fact]
    public void IsAncestor_RejectsInvalidIds()
    {
        Assert.False(ProcessSafety.IsAncestor(0));
        Assert.False(ProcessSafety.IsAncestor(-1));
    }

    [Fact]
    public void ButlerProcess_IsExcludedFromLearning()
    {
        Assert.True(ProcessSafety.IsButlerProcess("Butler"));
        Assert.True(ProcessSafety.IsButlerProcess("butler.exe"));
        Assert.True(ProcessSafety.IsButlerProcess("self", Environment.ProcessId));
        Assert.False(ProcessSafety.IsButlerProcess("chrome", 12345));
        Assert.False(ProcessSafety.IsButlerProcess("notepad"));
        Assert.True(ProcessSafety.IsVpnProcess("clash-verge"));
        Assert.True(ProcessSafety.IsVpnProcess("verge-mihomo"));
        Assert.True(ProcessSafety.IsVpnProcess("FlClash.exe"));
        Assert.False(ProcessSafety.IsVpnProcess("chrome"));
    }
}
