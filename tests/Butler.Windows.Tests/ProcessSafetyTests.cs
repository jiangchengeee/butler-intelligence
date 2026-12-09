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
}
