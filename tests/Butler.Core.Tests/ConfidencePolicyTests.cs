using Butler.Core.Policy;
using Xunit;

namespace Butler.Core.Tests;

public class ConfidencePolicyTests
{
    [Fact]
    public void AutoExecutes_AtThreshold()
    {
        Assert.True(ConfidencePolicy.ShouldAutoExecute(0.9));
    }

    [Fact]
    public void Asks_BelowThreshold()
    {
        Assert.False(ConfidencePolicy.ShouldAutoExecute(0.89));
    }
}
