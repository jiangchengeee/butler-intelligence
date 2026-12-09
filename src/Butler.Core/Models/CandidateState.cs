namespace Butler.Core.Models;

/// <summary>行为挖掘产出的候选状态（建议），最终需用户确认/修改/删除。</summary>
public sealed record CandidateState(
    string Name,
    string TimeSlot,
    string ForegroundApp,
    string TopAction,
    int EventCount,
    long TotalDurationMs,
    double TopActionRatio,
    double Confidence,
    IReadOnlyList<string> TypicalSequence);
