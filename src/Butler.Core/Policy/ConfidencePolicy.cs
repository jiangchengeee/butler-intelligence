namespace Butler.Core.Policy;

public enum RiskLevel
{
    Low,
    Medium,
    High
}

/// <summary>按风险分级的置信度策略：低风险 ≥0.8、中风险 ≥0.9 自动执行，高风险永不自动。</summary>
public static class ConfidencePolicy
{
    public const double LowRiskThreshold = 0.8;
    public const double MediumRiskThreshold = 0.9;

    public static bool ShouldAutoExecute(double confidence, RiskLevel risk)
    {
        return risk switch
        {
            RiskLevel.High => false,
            RiskLevel.Low => confidence >= LowRiskThreshold,
            _ => confidence >= MediumRiskThreshold
        };
    }
}
