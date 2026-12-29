using Butler.Core.Models;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;
using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _dir = TestPaths.NewDir("settings");

    [Fact]
    public void SaveAndLoad_RoundTripsValues()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var settings = new AppSettings
        {
            Permission = AiPermissionMode.SemiAuto,
            AlwaysOnTop = false,
            VpnGroup = "节点选择",
            IdleMinutes = 25
        };
        settings.CustomStates.Add(new StateDefinition(
            "custom-1", "写周报", "周五下午", new List<ButlerAction>
            {
                new("open_url", "https://example.com")
            }));
        settings.DismissedSuggestionKeys.Add("autostart:KuGou8");

        store.Save(settings);
        var loaded = store.Load();

        Assert.Equal(AiPermissionMode.SemiAuto, loaded.Permission);
        Assert.False(loaded.AlwaysOnTop);
        Assert.Equal("节点选择", loaded.VpnGroup);
        Assert.Equal(25, loaded.IdleMinutes);
        Assert.Contains("autostart:KuGou8", loaded.DismissedSuggestionKeys);
        var state = Assert.Single(loaded.CustomStates);
        Assert.Equal("写周报", state.Name);
        Assert.Equal("open_url", state.Sequence[0].Type);
    }

    [Fact]
    public void MissingFile_ReturnsDefaults()
    {
        var store = new SettingsStore(Path.Combine(_dir, "missing.json"));
        var settings = store.Load();

        Assert.Equal(AiPermissionMode.ReadOnly, settings.Permission);
        Assert.True(settings.ApiEnabled);
    }

    [Fact]
    public void CorruptFile_ReturnsDefaults()
    {
        var path = Path.Combine(_dir, "corrupt.json");
        File.WriteAllText(path, "{ this is not json");

        var settings = new SettingsStore(path).Load();

        Assert.Equal(AiPermissionMode.ReadOnly, settings.Permission);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}

public class StateCatalogTests : IDisposable
{
    private readonly string _dir = TestPaths.NewDir("catalog");

    [Fact]
    public void ServerState_IsImmediateMonitorOffShortcut()
    {
        var server = Assert.Single(AppSettings.BuiltInStates, s => s.Id == "server");
        Assert.Equal("服务器", server.Name);
        Assert.Contains(server.Sequence,
            a => a.Type == "set_system" && a.Payload == "monitor_off=now");
    }

    [Fact]
    public void DefaultCatalog_ContainsBuiltInStates()
    {
        var settings = new AppSettings();
        var catalog = new StateCatalog(settings, new SettingsStore(Path.Combine(_dir, "s.json")));

        Assert.Equal(AppSettings.BuiltInStates.Count, catalog.States.Count);
        Assert.Equal("daily", catalog.Current.Id);
    }

    [Fact]
    public void SwitchTo_PersistsCurrentState()
    {
        var path = Path.Combine(_dir, "s.json");
        var store = new SettingsStore(path);
        var settings = new AppSettings();
        var catalog = new StateCatalog(settings, store);

        catalog.SwitchTo("study");

        var reloaded = store.Load();
        Assert.Equal("study", reloaded.CurrentStateId);
        Assert.Equal("study", new StateCatalog(reloaded, store).Current.Id);
    }

    [Fact]
    public void AddCustom_PersistsAndAppearsInList()
    {
        var path = Path.Combine(_dir, "s.json");
        var store = new SettingsStore(path);
        var settings = new AppSettings();
        var catalog = new StateCatalog(settings, store);

        var added = catalog.AddCustom(new StateDefinition(
            "custom-x", "写代码", "专注写代码", new List<ButlerAction>()));

        Assert.True(added);
        Assert.Contains(catalog.States, s => s.Id == "custom-x");
        Assert.Contains(store.Load().CustomStates, s => s.Id == "custom-x");
    }

    [Fact]
    public void DuplicateCustom_IsRejected()
    {
        var settings = new AppSettings();
        var catalog = new StateCatalog(settings, new SettingsStore(Path.Combine(_dir, "s.json")));

        Assert.True(catalog.AddCustom(new StateDefinition("x", "X", "", new List<ButlerAction>())));
        Assert.False(catalog.AddCustom(new StateDefinition("x", "X2", "", new List<ButlerAction>())));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}

public class AutostartManagerTests
{
    [Theory]
    [InlineData("\"C:\\Apps\\Foo.exe\" --background", "Foo")]
    [InlineData("C:\\Apps\\Bar.exe --tray", "Bar")]
    [InlineData("\"C:\\Program Files\\My App\\Baz.exe\"", "Baz")]
    public void ExtractExecutableName_HandlesQuotesAndArguments(string command, string expected)
    {
        Assert.Equal(expected, AutostartManager.ExtractExecutableName(command));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ExtractExecutableName_EmptyInput_ReturnsNull(string? command)
    {
        Assert.Null(AutostartManager.ExtractExecutableName(command));
    }
}
