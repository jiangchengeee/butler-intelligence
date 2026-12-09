using Butler.Core.Mining;
using Butler.Core.Models;
using Xunit;

namespace Butler.Core.Tests;

public class BehaviorMinerTests
{
    [Fact]
    public void Mines_TopAction_ForEachHour()
    {
        var events = new[]
        {
            Ev(19, 30, "launch_app"),
            Ev(19, 35, "launch_app"),
            Ev(19, 40, "open_url"),
            Ev(20, 10, "open_url"),
            Ev(20, 12, "open_url")
        };

        var result = new BehaviorMiner(minEvents: 2).Mine(events);

        Assert.Equal(2, result.Count);

        var hour19 = Assert.Single(result, c => c.TimeSlot == "19:00");
        Assert.Equal("launch_app", hour19.TopAction);
        Assert.Equal(3, hour19.EventCount);
        Assert.Equal(2.0 / 3.0, hour19.TopActionRatio, 6);

        var hour20 = Assert.Single(result, c => c.TimeSlot == "20:00");
        Assert.Equal("open_url", hour20.TopAction);
        Assert.Equal(1.0, hour20.TopActionRatio, 6);
    }

    [Fact]
    public void FiltersOut_NoisyHours()
    {
        var events = new[] { Ev(19, 30, "launch_app") };

        var result = new BehaviorMiner(minEvents: 2).Mine(events);

        Assert.Empty(result);
    }

    private static BehaviorEvent Ev(int hour, int minute, string action) =>
        new(new DateTimeOffset(2026, 12, 9, hour, minute, 0, TimeSpan.Zero), "game", action, "x");
}
