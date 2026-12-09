using Butler.Core.Mining;
using Butler.Core.Models;
using Xunit;

namespace Butler.Core.Tests;

public class BehaviorMinerTests
{
    [Fact]
    public void Clusters_ByTimeSlot_AndForegroundApp()
    {
        var events = new[]
        {
            Ev(19, 30, "launch_app", "Steam", 1000),
            Ev(19, 35, "launch_app", "Steam", 2000),
            Ev(19, 40, "open_url", "Steam", 500),
            Ev(19, 20, "open_url", "Chrome", 800),
            Ev(19, 22, "open_url", "Chrome", 900)
        };

        var result = new BehaviorMiner(minEvents: 2).Mine(events);

        Assert.Equal(2, result.Count);

        var steam = Assert.Single(result, c => c.ForegroundApp == "Steam");
        Assert.Equal("launch_app", steam.TopAction);
        Assert.Equal(3, steam.EventCount);
        Assert.Equal(3500, steam.TotalDurationMs);
        Assert.Equal(2.0 / 3.0, steam.TopActionRatio, 6);

        var chrome = Assert.Single(result, c => c.ForegroundApp == "Chrome");
        Assert.Equal("open_url", chrome.TopAction);
        Assert.Equal(1700, chrome.TotalDurationMs);
    }

    [Fact]
    public void FiltersOut_NoisyGroups()
    {
        var events = new[] { Ev(19, 30, "launch_app", "Steam", 1000) };

        var result = new BehaviorMiner(minEvents: 2).Mine(events);

        Assert.Empty(result);
    }

    private static BehaviorEvent Ev(int hour, int minute, string action, string app, long duration) =>
        new(new DateTimeOffset(2026, 12, 9, hour, minute, 0, TimeSpan.Zero), "game", action, "x", app, duration);
}
