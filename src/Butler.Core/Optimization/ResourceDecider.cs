using Butler.Core.Policy;

namespace Butler.Core.Optimization;

public enum ResourceActionKind
{
    AutoClose,
    Ask,
    Ignore
}

public enum ResourceType
{
    Gpu,
    Memory
}

/// <summary>对某个后台进程的资源优化决策。</summary>
public sealed record ResourceAction(
    string ProcessName,
    ResourceType ResourceType,
    double NotNeededConfidence,
    ResourceActionKind Kind);

/// <summary>资源优化策略：推理"不需要"置信度 ≥ 阈值则自动关，否则先询问；无证据则不动作。</summary>
public static class ResourceDecider
{
    public static ResourceAction Decide(
        string processName,
        ResourceType resourceType,
        double notNeededConfidence,
        RiskLevel risk = RiskLevel.Medium)
    {
        var kind = ConfidencePolicy.ShouldAutoExecute(notNeededConfidence, risk)
            ? ResourceActionKind.AutoClose
            : notNeededConfidence > 0
                ? ResourceActionKind.Ask
                : ResourceActionKind.Ignore;

        return new ResourceAction(processName, resourceType, notNeededConfidence, kind);
    }
}
