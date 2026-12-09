using Butler.Core.Models;

namespace Butler.Core.Mining;

/// <summary>按空闲间隔把行为事件切成会话；相邻事件间隔超过阈值则开新会话。</summary>
public sealed class SessionSegmenter
{
    private readonly TimeSpan _idleThreshold;

    public SessionSegmenter(TimeSpan? idleThreshold = null)
        => _idleThreshold = idleThreshold ?? TimeSpan.FromMinutes(30);

    public IReadOnlyList<BehaviorSession> Segment(IEnumerable<BehaviorEvent> events)
    {
        var ordered = events.OrderBy(e => e.Timestamp).ToList();
        var sessions = new List<BehaviorSession>();
        List<BehaviorEvent>? current = null;

        foreach (var e in ordered)
        {
            if (current is null)
            {
                current = new List<BehaviorEvent> { e };
                continue;
            }

            if (e.Timestamp - current[^1].Timestamp > _idleThreshold)
            {
                sessions.Add(ToSession(current));
                current = new List<BehaviorEvent> { e };
            }
            else
            {
                current.Add(e);
            }
        }

        if (current is not null)
            sessions.Add(ToSession(current));

        return sessions;
    }

    private static BehaviorSession ToSession(List<BehaviorEvent> events) =>
        new(events[0].Timestamp, events[^1].Timestamp, events);
}
