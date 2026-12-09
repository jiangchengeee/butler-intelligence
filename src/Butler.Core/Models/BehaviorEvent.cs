namespace Butler.Core.Models;

/// <summary>一条行为事件，用于长期学习。</summary>
public sealed record BehaviorEvent(
    DateTimeOffset Timestamp,
    string StateId,
    string ActionType,
    string Payload,
    string? ForegroundApp = null,
    long DurationMs = 0);
