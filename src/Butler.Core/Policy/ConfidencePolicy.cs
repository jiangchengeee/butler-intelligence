namespace Butler.Core.Policy;

/// <summary>全局统一的置信度策略：≥阈值自动执行，否则先询问。</summary>
public static class ConfidencePolicy
{
    public const double AutoExecuteThreshold = 0.9;

    public static bool ShouldAutoExecute(double confidence) => confidence >= AutoExecuteThreshold;
}
