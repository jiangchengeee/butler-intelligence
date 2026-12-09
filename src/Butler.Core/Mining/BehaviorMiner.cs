using Butler.Core.Models;

namespace Butler.Core.Mining;

/// <summary>行为挖掘 v2：按「时段 + 前台程序」聚类，产出候选状态。</summary>
public sealed class BehaviorMiner
{
    private readonly int _minEvents;

    public BehaviorMiner(int minEvents = 2) => _minEvents = minEvents;

    public IReadOnlyList<CandidateState> Mine(IEnumerable<BehaviorEvent> events)
    {
        var groups = new Dictionary<(int Hour, string App), Bucket>();

        foreach (var e in events)
        {
            var app = string.IsNullOrWhiteSpace(e.ForegroundApp) ? "未知程序" : e.ForegroundApp;
            var key = (e.Timestamp.Hour, app);

            if (!groups.TryGetValue(key, out var bucket))
            {
                bucket = new Bucket();
                groups[key] = bucket;
            }

            bucket.Actions[e.ActionType] = bucket.Actions.GetValueOrDefault(e.ActionType) + 1;
            bucket.DurationMs += e.DurationMs;
            bucket.Count++;
        }

        var result = new List<CandidateState>();
        foreach (var ((hour, app), bucket) in groups
                     .OrderBy(kv => kv.Key.Hour)
                     .ThenBy(kv => kv.Key.App))
        {
            if (bucket.Count < _minEvents)
                continue;

            var top = bucket.Actions.OrderByDescending(kv => kv.Value).First();
            result.Add(new CandidateState(
                Name: $"{TimeSlotName(hour)} · {app}",
                TimeSlot: $"{hour:D2}:00",
                ForegroundApp: app,
                TopAction: top.Key,
                EventCount: bucket.Count,
                TotalDurationMs: bucket.DurationMs,
                TopActionRatio: (double)top.Value / bucket.Count));
        }

        return result;
    }

    private static string TimeSlotName(int hour) => hour switch
    {
        >= 0 and < 6 => $"凌晨 {hour} 点",
        >= 6 and < 9 => $"早上 {hour} 点",
        >= 9 and < 12 => $"上午 {hour} 点",
        >= 12 and < 14 => $"中午 {hour} 点",
        >= 14 and < 18 => $"下午 {hour} 点",
        >= 18 and < 20 => $"傍晚 {hour} 点",
        _ => $"晚上 {hour} 点"
    };

    private sealed class Bucket
    {
        public Dictionary<string, int> Actions { get; } = new();
        public long DurationMs { get; set; }
        public int Count { get; set; }
    }
}
