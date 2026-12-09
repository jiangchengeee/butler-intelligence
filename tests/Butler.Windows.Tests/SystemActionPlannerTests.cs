using Butler.Core.Models;
using Butler.Core.Policy;
using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class SystemActionPlannerTests
{
    [Fact]
    public void OpenUrl_IsLowRisk()
    {
        var plan = SystemActionPlanner.Plan(new ButlerAction("open_url", "https://example.com"));

        Assert.Equal(SystemActionKind.OpenUrl, plan.Kind);
        Assert.Equal(RiskLevel.Low, plan.Risk);
        Assert.Equal("https://example.com", plan.Target);
    }

    [Fact]
    public void CloseApp_NormalizesPathToProcessName()
    {
        var plan = SystemActionPlanner.Plan(
            new ButlerAction("close_app", "\"C:\\Program Files\\Foo\\foo.exe\""));

        Assert.Equal(SystemActionKind.CloseApp, plan.Kind);
        Assert.Equal("foo", plan.Target);
        Assert.Equal(RiskLevel.Medium, plan.Risk);
    }

    [Fact]
    public void SetSystem_ParsesMultiplePairs()
    {
        var plan = SystemActionPlanner.Plan(
            new ButlerAction("set_system", "power_plan=high_performance; notifications=off"));

        Assert.Equal(SystemActionKind.SetSystem, plan.Kind);
        Assert.NotNull(plan.Settings);
        Assert.Equal("high_performance", plan.Settings!["power_plan"]);
        Assert.Equal("off", plan.Settings["notifications"]);
    }

    [Fact]
    public void Shutdown_DefaultsTo60SecondBuffer_AndIsHighRisk()
    {
        var plan = SystemActionPlanner.Plan(new ButlerAction("shutdown", "shutdown"));

        Assert.Equal(SystemActionKind.Power, plan.Kind);
        Assert.Equal("shutdown", plan.Target);
        Assert.Equal("60", plan.Arguments);
        Assert.Equal(RiskLevel.High, plan.Risk);
    }

    [Fact]
    public void Shutdown_ParsesDelay_AndIsHighRisk()
    {
        var plan = SystemActionPlanner.Plan(new ButlerAction("shutdown", "restart delay=60"));

        Assert.Equal(SystemActionKind.Power, plan.Kind);
        Assert.Equal("restart", plan.Target);
        Assert.Equal("60", plan.Arguments);
        Assert.Equal(RiskLevel.High, plan.Risk);
    }

    [Fact]
    public void RunScript_IsHighRisk()
    {
        var plan = SystemActionPlanner.Plan(new ButlerAction("run_script", "Write-Host hi"));

        Assert.Equal(SystemActionKind.RunScript, plan.Kind);
        Assert.Equal(RiskLevel.High, plan.Risk);
    }

    [Fact]
    public void UnknownAction_IsHighRiskAndUnknown()
    {
        var plan = SystemActionPlanner.Plan(new ButlerAction("hack_the_planet", "now"));

        Assert.Equal(SystemActionKind.Unknown, plan.Kind);
        Assert.Equal(RiskLevel.High, plan.Risk);
    }

    [Theory]
    [InlineData("power_plan=balanced", "power_plan", "balanced")]
    [InlineData("volume=30;theme=dark", "theme", "dark")]
    [InlineData("notifications = off , volume = 20", "notifications", "off")]
    public void ParseSettings_HandlesWhitespaceAndSeparators(string payload, string key, string value)
    {
        var settings = SystemActionPlanner.ParseSettings(payload);
        Assert.Equal(value, settings[key]);
    }
}
