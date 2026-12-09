using Butler.Core.Models;

namespace Butler.Core.Mining;

/// <summary>行为挖掘 v3：按「工作日/周末 + 时段 + 前台程序」聚类，以时长占比作置信度。</summary>
public sealed class BehaviorMiner
{
    private readonly int _minEvents;
    private readonly double _minConfidence;
    private readonly int _minDays;

    public BehaviorMiner(int minEvents = 2, double minConfidence = 0.0, int minDays = 1)
    {
        _minEvents = minEvents;
        _minConfidence = minConfidence;
        _minDays = Math.Max(1, minDays);
    }

    public IReadOnlyList<CandidateState> Mine(IEnumerable<BehaviorEvent> events)
    {
        var groups = new Dictionary<(bool Weekend, int Hour, string App), Bucket>();

        foreach (var e in events)
        {
            var app = string.IsNullOrWhiteSpace(e.ForegroundApp) ? "未知程序" : e.ForegroundApp;
            var key = (IsWeekend(e.Timestamp), e.Timestamp.Hour, app);

            if (!groups.TryGetValue(key, out var bucket))
            {
                bucket = new Bucket();
                groups[key] = bucket;
            }

            bucket.Actions[e.ActionType] = bucket.Actions.GetValueOrDefault(e.ActionType) + 1;
            bucket.ActionDurations[e.ActionType] = bucket.ActionDurations.GetValueOrDefault(e.ActionType) + e.DurationMs;
            bucket.OrderedActions.Add(e.ActionType);
            bucket.TotalDurationMs += e.DurationMs;
            bucket.Count++;
            bucket.Days.Add(DateOnly.FromDateTime(e.Timestamp.LocalDateTime));
        }

        var result = new List<CandidateState>();
        foreach (var ((weekend, hour, app), bucket) in groups
                     .OrderBy(kv => kv.Key.Weekend)
                     .ThenBy(kv => kv.Key.Hour)
                     .ThenBy(kv => kv.Key.App))
        {
            if (bucket.Count < _minEvents || bucket.Days.Count < _minDays)
                continue;

            var top = bucket.Actions.OrderByDescending(kv => kv.Value).First();
            var topRatio = (double)top.Value / bucket.Count;
            var confidence = bucket.TotalDurationMs > 0
                ? (double)bucket.ActionDurations[top.Key] / bucket.TotalDurationMs
                : topRatio;

            if (confidence < _minConfidence)
                continue;

            var dayKind = weekend ? "周末" : "工作日";
            result.Add(new CandidateState(
                Name: $"{dayKind} {TimeSlotName(hour)} · {app}",
                DayKind: dayKind,
                TimeSlot: $"{hour:D2}:00",
                ForegroundApp: app,
                TopAction: top.Key,
                EventCount: bucket.Count,
                TotalDurationMs: bucket.TotalDurationMs,
                TopActionRatio: topRatio,
                Confidence: confidence,
                TypicalSequence: MostFrequentBigram(bucket.OrderedActions)));
        }

        return result;
    }

    private static bool IsWeekend(DateTimeOffset ts) =>
        ts.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    private static IReadOnlyList<string> MostFrequentBigram(List<string> actions)
    {
        if (actions.Count < 2)
            return Array.Empty<string>();

        var bigrams = new Dictionary<string, int>();
        for (var i = 0; i + 1 < actions.Count; i++)
        {
            var key = actions[i] + "\u0001" + actions[i + 1];
            bigrams[key] = bigrams.GetValueOrDefault(key) + 1;
        }

        var top = bigrams.OrderByDescending(kv => kv.Value).First().Key;
        return top.Split('\u0001');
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
        public Dictionary<string, long> ActionDurations { get; } = new();
        public List<string> OrderedActions { get; } = new();
        public HashSet<DateOnly> Days { get; } = new();
        public long TotalDurationMs { get; set; }
        public int Count { get; set; }
    }
}
