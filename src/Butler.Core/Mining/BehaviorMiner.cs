using Butler.Core.Models;

namespace Butler.Core.Mining;

/// <summary>行为挖掘 v1：按小时分桶，每个时段找出最高频动作，产出候选状态。</summary>
public sealed class BehaviorMiner
{
    private readonly int _minEvents;

    public BehaviorMiner(int minEvents = 2) => _minEvents = minEvents;

    public IReadOnlyList<CandidateState> Mine(IEnumerable<BehaviorEvent> events)
    {
        var byHour = new SortedDictionary<int, Dictionary<string, int>>();

        foreach (var e in events)
        {
            var hour = e.Timestamp.Hour;
            if (!byHour.TryGetValue(hour, out var counter))
            {
                counter = new Dictionary<string, int>();
                byHour[hour] = counter;
            }
            counter[e.ActionType] = counter.GetValueOrDefault(e.ActionType) + 1;
        }

        var result = new List<CandidateState>();
        foreach (var (hour, counter) in byHour)
        {
            var total = counter.Values.Sum();
            if (total < _minEvents)
                continue;

            var top = counter.OrderByDescending(kv => kv.Value).First();
            result.Add(new CandidateState(
                TimeSlotName(hour),
                $"{hour:D2}:00",
                top.Key,
                total,
                (double)top.Value / total));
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
}
