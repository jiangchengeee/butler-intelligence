using Butler.Core.Policy;
using Xunit;

namespace Butler.Core.Tests;

public class ConfidencePolicyTests
{
    [Fact]
    public void LowRisk_AutoExecutes_AtThreshold()
    {
        Assert.True(ConfidencePolicy.ShouldAutoExecute(0.8, RiskLevel.Low));
    }

    [Fact]
    public void LowRisk_Asks_BelowThreshold()
    {
        Assert.False(ConfidencePolicy.ShouldAutoExecute(0.79, RiskLevel.Low));
    }

    [Fact]
    public void MediumRisk_AutoExecutes_AtThreshold()
    {
        Assert.True(ConfidencePolicy.ShouldAutoExecute(0.9, RiskLevel.Medium));
    }

    [Fact]
    public void MediumRisk_Asks_BelowThreshold()
    {
        Assert.False(ConfidencePolicy.ShouldAutoExecute(0.89, RiskLevel.Medium));
    }

    [Fact]
    public void HighRisk_NeverAutoExecutes()
    {
        Assert.False(ConfidencePolicy.ShouldAutoExecute(1.0, RiskLevel.High));
    }
}
