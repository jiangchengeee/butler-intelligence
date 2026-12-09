using Butler.Core.Mining;
using Butler.Core.Models;
using Xunit;

namespace Butler.Core.Tests;

public class BehaviorMinerTests
{
    [Fact]
    public void SameDayPattern_DoesNotSatisfyMinDays()
    {
        var events = new[]
        {
            Ev(16, 0, "foreground", "chrome", 1000),
            Ev(16, 10, "foreground", "chrome", 1000),
            Ev(16, 20, "foreground", "chrome", 1000)
        };

        Assert.Empty(new BehaviorMiner(minEvents: 2, minDays: 2).Mine(events));
    }

    [Fact]
    public void Pattern_AcrossTwoDays_SatisfiesMinDays()
    {
        var events = new[]
        {
            new BehaviorEvent(new DateTimeOffset(2026, 12, 9, 16, 0, 0, TimeSpan.Zero), "game", "foreground", "x", "chrome", 1000),
            new BehaviorEvent(new DateTimeOffset(2026, 12, 10, 16, 10, 0, TimeSpan.Zero), "game", "foreground", "x", "chrome", 1000)
        };

        var result = new BehaviorMiner(minEvents: 2, minDays: 2).Mine(events);
        Assert.Single(result);
    }

    [Fact]
    public void Clusters_ByTimeSlot_AndForegroundApp()
    {
        var events = new[]
        {
            Ev(19, 30, "open_url", "Steam", 500),
            Ev(19, 31, "launch_app", "Steam", 1000),
            Ev(19, 32, "launch_app", "Steam", 1000),
            Ev(19, 33, "launch_app", "Steam", 1000),
            Ev(19, 20, "open_url", "Chrome", 800),
            Ev(19, 22, "open_url", "Chrome", 900)
        };

        var result = new BehaviorMiner(minEvents: 2).Mine(events);

        Assert.Equal(2, result.Count);

        var steam = Assert.Single(result, c => c.ForegroundApp == "Steam");
        Assert.Equal("工作日", steam.DayKind);
        Assert.Equal("launch_app", steam.TopAction);
        Assert.Equal(4, steam.EventCount);
        Assert.Equal(3500, steam.TotalDurationMs);
        Assert.Equal(3.0 / 4.0, steam.TopActionRatio, 6);
        Assert.Equal(new[] { "launch_app", "launch_app" }, steam.TypicalSequence);

        var chrome = Assert.Single(result, c => c.ForegroundApp == "Chrome");
        Assert.Equal("open_url", chrome.TopAction);
        Assert.Equal(1700, chrome.TotalDurationMs);
        Assert.Equal(new[] { "open_url", "open_url" }, chrome.TypicalSequence);
    }

    [Fact]
    public void FiltersOut_NoisyGroups()
    {
        var events = new[] { Ev(19, 30, "launch_app", "Steam", 1000) };

        var result = new BehaviorMiner(minEvents: 2).Mine(events);

        Assert.Empty(result);
    }

    [Fact]
    public void FiltersOut_LowConfidence()
    {
        var events = new[]
        {
            Ev(19, 30, "open_url", "Steam", 500),
            Ev(19, 31, "launch_app", "Steam", 500),
            Ev(19, 32, "set_system", "Steam", 500),
            Ev(19, 33, "clean_cache", "Steam", 500)
        };

        var result = new BehaviorMiner(minEvents: 2, minConfidence: 0.6).Mine(events);

        Assert.Empty(result);
    }

    [Fact]
    public void Separates_Weekend_From_Weekday()
    {
        var events = new[]
        {
            new BehaviorEvent(new DateTimeOffset(2026, 12, 9, 19, 30, 0, TimeSpan.Zero), "game", "launch_app", "x", "Steam", 1000),
            new BehaviorEvent(new DateTimeOffset(2026, 12, 9, 19, 35, 0, TimeSpan.Zero), "game", "launch_app", "x", "Steam", 1000),
            new BehaviorEvent(new DateTimeOffset(2026, 12, 12, 19, 30, 0, TimeSpan.Zero), "game", "launch_app", "x", "Steam", 1000),
            new BehaviorEvent(new DateTimeOffset(2026, 12, 12, 19, 35, 0, TimeSpan.Zero), "game", "launch_app", "x", "Steam", 1000)
        };

        var result = new BehaviorMiner(minEvents: 2).Mine(events);

        Assert.Equal(2, result.Count);
        Assert.Contains(result, c => c.DayKind == "工作日");
        Assert.Contains(result, c => c.DayKind == "周末");
    }

    private static BehaviorEvent Ev(int hour, int minute, string action, string app, long duration) =>
        new(new DateTimeOffset(2026, 12, 9, hour, minute, 0, TimeSpan.Zero), "game", action, "x", app, duration);
}
