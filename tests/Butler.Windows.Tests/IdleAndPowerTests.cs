using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class IdleWatcherTests
{
    [Fact]
    public void BelowThreshold_DoesNothing()
    {
        var watcher = new IdleWatcher(TimeSpan.FromMinutes(15));
        Assert.False(watcher.Tick(TimeSpan.FromMinutes(5)));
        Assert.False(watcher.IsIdle);
    }

    [Fact]
    public void CrossingThreshold_RaisesIdleOnce()
    {
        var watcher = new IdleWatcher(TimeSpan.FromMinutes(15));
        var entered = 0;
        watcher.IdleEntered += _ => entered++;

        Assert.True(watcher.Tick(TimeSpan.FromMinutes(15)));
        Assert.False(watcher.Tick(TimeSpan.FromMinutes(20)));
        Assert.True(watcher.IsIdle);
        Assert.Equal(1, entered);
    }

    [Fact]
    public void ReturningInput_RaisesResumeOnce()
    {
        var watcher = new IdleWatcher(TimeSpan.FromMinutes(15));
        var resumed = 0;
        watcher.Resumed += _ => resumed++;

        watcher.Tick(TimeSpan.FromMinutes(20));
        Assert.True(watcher.Tick(TimeSpan.FromSeconds(2)));
        Assert.False(watcher.Tick(TimeSpan.FromSeconds(1)));
        Assert.False(watcher.IsIdle);
        Assert.Equal(1, resumed);
    }
}

public class PowerPlanTests
{
    [Fact]
    public void ParseActiveGuid_ExtractsFirstGuid()
    {
        const string output = """
            电源方案 GUID: 381b4222-f694-41f0-9685-ff5bb260df2e  (均衡)
            """;

        Assert.Equal(PowerPlans.BalancedGuid, PowerPlans.ParseActiveGuid(output));
    }

    [Fact]
    public void ParseActiveGuid_ReturnsNullForNoGuid()
    {
        Assert.Null(PowerPlans.ParseActiveGuid("no guid here"));
    }

    [Theory]
    [InlineData("high_performance", PowerPlans.HighPerformanceGuid)]
    [InlineData("balanced", PowerPlans.BalancedGuid)]
    [InlineData("power_saver", PowerPlans.PowerSaverGuid)]
    [InlineData("高性能", PowerPlans.HighPerformanceGuid)]
    public void Resolve_KnownNames(string name, string expected)
    {
        Assert.Equal(expected, PowerPlans.Resolve(name));
    }

    [Fact]
    public void Resolve_UnknownName_ReturnsNull()
    {
        Assert.Null(PowerPlans.Resolve("turbo"));
    }
}

public class NvidiaSmiParserTests
{
    [Fact]
    public void ParsesNameAndMemory()
    {
        var sample = NvidiaSmiParser.Parse("NVIDIA GeForce RTX 4070, 2048, 12282");
        Assert.NotNull(sample);
        Assert.Equal("NVIDIA GeForce RTX 4070", sample!.Name);
        Assert.Equal(2048, sample.UsedMb);
        Assert.Equal(12282, sample.TotalMb);
    }

    [Fact]
    public void SkipsEmptyLines()
    {
        var sample = NvidiaSmiParser.Parse("\n  \nNVIDIA RTX 3060, 100, 12288\n");
        Assert.NotNull(sample);
        Assert.Equal("NVIDIA RTX 3060", sample!.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("name, notanumber, 100")]
    public void InvalidInput_ReturnsNull(string input)
    {
        Assert.Null(NvidiaSmiParser.Parse(input));
    }
}
