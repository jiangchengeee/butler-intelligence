using Butler.Core.Infrastructure;
using Butler.Core.Models;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;
using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class ResourceReclaimerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 20, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void NeverSeenLongRunningProcess_IsSuggested()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            100, "background", 900L * 1024 * 1024, Now.AddHours(-2), false, null));

        var reclaimer = new ResourceReclaimer(
            inventory, new InMemoryEventStore(), () => new AppSettings(), NullAppLog.Instance);

        var suggestions = reclaimer.Scan(Now, "chrome");

        var suggestion = Assert.Single(suggestions);
        Assert.Equal(ButlerSuggestionKind.Resource, suggestion.Kind);
        Assert.Contains("background", suggestion.Title);
        Assert.Equal("close_app", suggestion.Action!.Type);
        Assert.True(suggestion.Confidence >= 0.9);
    }

    [Fact]
    public void RecentlySeenProcess_IsIgnored()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            100, "background", 900L * 1024 * 1024, Now.AddHours(-2), false, null));

        var store = new InMemoryEventStore();
        store.Append(new BehaviorEvent(
            Now.AddHours(-1), "game", "foreground", "", "background", 1000));

        var reclaimer = new ResourceReclaimer(
            inventory, store, () => new AppSettings(), NullAppLog.Instance);

        Assert.Empty(reclaimer.Scan(Now, "chrome"));
    }

    [Fact]
    public void ForegroundProcess_IsIgnored()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            100, "background", 900L * 1024 * 1024, Now.AddHours(-2), false, null));

        var reclaimer = new ResourceReclaimer(
            inventory, new InMemoryEventStore(), () => new AppSettings(), NullAppLog.Instance);

        Assert.Empty(reclaimer.Scan(Now, "background"));
    }

    [Fact]
    public void WhitelistedProcess_IsIgnored()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            100, "explorer", 900L * 1024 * 1024, Now.AddHours(-2), false, null));

        var reclaimer = new ResourceReclaimer(
            inventory, new InMemoryEventStore(), () => new AppSettings(), NullAppLog.Instance);

        Assert.Empty(reclaimer.Scan(Now, "chrome"));
    }

    [Fact]
    public void StartupProcess_IsIgnored()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            100, "background", 900L * 1024 * 1024, Now.AddHours(-2), false, null));

        var reclaimer = new ResourceReclaimer(
            inventory, new InMemoryEventStore(), () => new AppSettings(), NullAppLog.Instance);

        Assert.Empty(reclaimer.Scan(Now, "chrome", new[] { "background" }));
    }

    [Fact]
    public void NodeProcess_IsNeverTouched_EvenInFullAuto()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            4242, "node", 1200L * 1024 * 1024, Now.AddHours(-3), false, null));

        var settings = new AppSettings
        {
            Permission = AiPermissionMode.FullAuto,
            AllowAutoCloseBackgroundApps = true
        };

        var reclaimer = new ResourceReclaimer(
            inventory, new InMemoryEventStore(), () => settings, NullAppLog.Instance);

        Assert.Empty(reclaimer.Scan(Now, "chrome"));
    }

    [Fact]
    public void CurrentProcess_IsNeverTouched()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            Environment.ProcessId, "testhost", 900L * 1024 * 1024, Now.AddHours(-2), false, null));

        var reclaimer = new ResourceReclaimer(
            inventory, new InMemoryEventStore(), () => new AppSettings(), NullAppLog.Instance);

        Assert.Empty(reclaimer.Scan(Now, "chrome"));
    }

    [Fact]
    public void SmallProcess_IsIgnored()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            100, "small", 100L * 1024 * 1024, Now.AddHours(-2), false, null));

        var reclaimer = new ResourceReclaimer(
            inventory, new InMemoryEventStore(), () => new AppSettings(), NullAppLog.Instance);

        Assert.Empty(reclaimer.Scan(Now, "chrome"));
    }
}

public class ProactiveSuggestionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 20, 0, 0, TimeSpan.FromHours(8));

    private static List<BehaviorEvent> Events(int count = 12)
    {
        var list = new List<BehaviorEvent>();
        for (var i = 0; i < count; i++)
        {
            list.Add(new BehaviorEvent(
                Now.AddMinutes(-i), "work", "foreground", "", "chrome", 1000));
        }

        return list;
    }

    [Fact]
    public void UnusedStartupItem_IsSuggested()
    {
        var startup = new FakeStartupSource();
        startup.Items.Add(new StartupItem(
            "UnusedApp", "\"C:\\Apps\\UnusedApp.exe\" --tray", "HKCU"));

        var service = new ProactiveSuggestionService(startup, new FakeProcessInventory());
        var suggestions = service.Generate(Events(), Now, null);

        var suggestion = Assert.Single(suggestions);
        Assert.Contains("UnusedApp", suggestion.Title);
        Assert.Equal("set_system", suggestion.Action!.Type);
        Assert.Contains("autostart=off", suggestion.Action.Payload);
    }

    [Fact]
    public void UsedStartupItem_IsNotSuggested()
    {
        var startup = new FakeStartupSource();
        startup.Items.Add(new StartupItem("Chrome", "\"C:\\Chrome\\chrome.exe\"", "HKCU"));

        var service = new ProactiveSuggestionService(startup, new FakeProcessInventory());
        Assert.Empty(service.Generate(Events(), Now, null));
    }

    [Fact]
    public void HklmStartupItem_IsNotSuggested()
    {
        var startup = new FakeStartupSource();
        startup.Items.Add(new StartupItem("Global", "\"C:\\Apps\\Other.exe\"", "HKLM"));

        var service = new ProactiveSuggestionService(startup, new FakeProcessInventory());
        Assert.Empty(service.Generate(Events(), Now, null));
    }

    [Fact]
    public void ColdStart_DoesNotSuggest()
    {
        var startup = new FakeStartupSource();
        startup.Items.Add(new StartupItem("UnusedApp", "\"C:\\Apps\\UnusedApp.exe\"", "HKCU"));

        var service = new ProactiveSuggestionService(startup, new FakeProcessInventory());
        Assert.Empty(service.Generate(Events(count: 3), Now, null));
    }

    [Fact]
    public void HeavyUnusedBackgroundProcess_IsSuggested()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            42, "heavytool", 1200L * 1024 * 1024, Now.AddHours(-3), false, null));

        var service = new ProactiveSuggestionService(new FakeStartupSource(), inventory);
        var suggestions = service.Generate(Events(), Now, null);

        var suggestion = Assert.Single(suggestions);
        Assert.Contains("heavytool", suggestion.Title);
        Assert.Equal("close_app", suggestion.Action!.Type);
    }

    [Fact]
    public void RunningStartupApp_IsNotSuggested()
    {
        var startup = new FakeStartupSource();
        startup.Items.Add(new StartupItem(
            "KuGou8", "\"D:\\Program Files\\KuGou\\KuGou.exe\" -Mini", "HKCU"));

        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(100, "KuGou", 200L * 1024 * 1024, Now.AddHours(-2), false, null));

        var service = new ProactiveSuggestionService(startup, inventory);
        Assert.Empty(service.Generate(Events(), Now, null));
    }

    [Fact]
    public void NodeProcess_IsNotSuggested()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(
            4242, "node", 1200L * 1024 * 1024, Now.AddHours(-3), false, null));

        var service = new ProactiveSuggestionService(new FakeStartupSource(), inventory);

        Assert.Empty(service.Generate(Events(), Now, null));
    }

    [Fact]
    public void SameSuggestion_IsSuppressedWithinCooldown()
    {
        var startup = new FakeStartupSource();
        startup.Items.Add(new StartupItem("UnusedApp", "\"C:\\Apps\\UnusedApp.exe\"", "HKCU"));

        var service = new ProactiveSuggestionService(startup, new FakeProcessInventory());
        Assert.NotEmpty(service.Generate(Events(), Now, null));
        Assert.Empty(service.Generate(Events(), Now.AddHours(1), null));
        Assert.NotEmpty(service.Generate(Events(), Now.AddHours(7), null));
    }
}
