using System.Net;
using Butler.Windows.Services.Vpn;

namespace Butler.Windows.Tests;

public class ClashVergeConfigTests : IDisposable
{
    private readonly string _dir = TestPaths.NewDir("clash-verge");

    [Fact]
    public void Read_ParsesControllerSecretAndPort()
    {
        var path = Path.Combine(_dir, "clash-verge.yaml");
        File.WriteAllText(path, """
            mixed-port: 7897
            external-controller: 127.0.0.1:9097
            secret: "abc"
            tun:
              enable: false
            """);

        var config = ClashVergeConfigReader.Read(path);

        Assert.Equal("http://127.0.0.1:9097", config.ControllerUrl);
        Assert.Equal("abc", config.Secret);
        Assert.Equal(7897, config.MixedPort);
    }

    [Fact]
    public void Read_MissingFile_UsesDefaults()
    {
        var config = ClashVergeConfigReader.Read(Path.Combine(_dir, "missing.yaml"));

        Assert.Equal("http://127.0.0.1:9097", config.ControllerUrl);
        Assert.Equal(7897, config.MixedPort);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}

public class ClashVergeControllerTests
{
    [Fact]
    public async Task SystemProxyToggle_UsesRegistrySetter_WithoutHttp()
    {
        var handler = new StubHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };

        bool? enabled = null;
        string? server = null;
        var controller = new ClashVpnController(
            http,
            "节点选择",
            null,
            "Clash Verge",
            manageSystemProxy: true,
            systemProxyPort: 7897,
            systemProxySetter: (value, address) => { enabled = value; server = address; },
            canAutoToggle: true);

        await controller.SetEnabledAsync(true);

        Assert.True(enabled);
        Assert.Equal("127.0.0.1:7897", server);
        Assert.Empty(handler.Requests);
        Assert.True(controller.CanAutoToggle);
        Assert.True(controller.ManageSystemProxy);
    }
}
