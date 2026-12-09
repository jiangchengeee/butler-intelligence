using Butler.Core.Optimization;
using Xunit;

namespace Butler.Core.Tests;

public class ResourceDeciderTests
{
    [Fact]
    public void AutoCloses_WhenConfidenceReachesThreshold()
    {
        var decision = ResourceDecider.Decide("app.exe", ResourceType.Gpu, 0.9);
        Assert.Equal(ResourceActionKind.AutoClose, decision.Kind);
    }

    [Fact]
    public void Asks_WhenConfidenceBelowThreshold()
    {
        var decision = ResourceDecider.Decide("app.exe", ResourceType.Gpu, 0.89);
        Assert.Equal(ResourceActionKind.Ask, decision.Kind);
    }

    [Fact]
    public void Ignores_WhenNoEvidence()
    {
        var decision = ResourceDecider.Decide("app.exe", ResourceType.Memory, 0);
        Assert.Equal(ResourceActionKind.Ignore, decision.Kind);
    }

    [Fact]
    public void AppliesSameRule_ToMemory()
    {
        var decision = ResourceDecider.Decide("chrome.exe", ResourceType.Memory, 0.95);
        Assert.Equal(ResourceActionKind.AutoClose, decision.Kind);
        Assert.Equal(ResourceType.Memory, decision.ResourceType);
    }
}
