using Butler.Core.Models;

namespace Butler.Core.Mining;

/// <summary>一段连续行为会话。</summary>
public sealed record BehaviorSession(
    DateTimeOffset Start,
    DateTimeOffset End,
    IReadOnlyList<BehaviorEvent> Events);
