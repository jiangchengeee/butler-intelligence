using Butler.Core.Abstractions;
using Butler.Core.Vpn;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;
using Butler.Windows.Services;
using Butler.Windows.Services.Vpn;

namespace Butler.Windows.Tests;

public class FlClashConfigTests
{
    private const string Prefs = """
        {"flutter.config":"{\"patchClashConfig\":{\"mixed-port\":7890,\"external-controller\":\"\",\"tun\":{\"enable\":true}},\"networkProps\":{\"systemProxy\":true},\"vpnProps\":{\"enable\":true}}"}
        """;

    [Fact]
    public void Parse_ReadsFlClashModeAndPort()
    {
        var config = FlClashConfigReader.Parse(Prefs);

        Assert.NotNull(config);
        Assert.True(config!.VpnEnabled);
        Assert.True(config.SystemProxy);
        Assert.True(config.Tun);
        Assert.Equal(7890, config.MixedPort);
        Assert.Null(config.ExternalController);
        Assert.Equal("127.0.0.1:7890", config.ProxyServer);
    }

    [Fact]
    public void Parse_YamlOverridesControllerAndSecret()
    {
        const string yaml = """
            mixed-port: 7891
            external-controller: "127.0.0.1:9097"
            secret: "s3cret"
            """;

        var config = FlClashConfigReader.Parse(Prefs, yaml);

        Assert.NotNull(config);
        Assert.Equal(7891, config!.MixedPort);
        Assert.Equal("http://127.0.0.1:9097", config.ExternalController);
        Assert.Equal("s3cret", config.Secret);
        Assert.True(config.HasExternalController);
    }

    [Fact]
    public void Parse_EmptyInput_ReturnsNull()
    {
        Assert.Null(FlClashConfigReader.Parse(null, null));
    }
}

public class FlClashStatusTests
{
    [Fact]
    public void SystemProxy_ShowsDetectedAndActionableHint()
    {
        var controller = new FlClashVpnController(
            new FlClashConfig(true, true, false, 7890, null, null),
            () => true);

        var status = controller.GetStatus();

        Assert.True(status.Enabled);
        Assert.Contains("FlClash 运行中", status.Message);
        Assert.Contains("系统代理", status.Message);
        Assert.Contains("未开启外部控制", status.Message);
    }

    [Fact]
    public void TunMode_IsReportedAsEnabled()
    {
        var controller = new FlClashVpnController(
            new FlClashConfig(true, false, true, 7890, null, null),
            () => false);

        var status = controller.GetStatus();

        Assert.True(status.Enabled);
        Assert.Contains("TUN", status.Message);
    }

    [Fact]
    public void NoTransport_IsReportedAsNotEnabled()
    {
        var controller = new FlClashVpnController(
            new FlClashConfig(true, false, false, 7890, null, null),
            () => false);

        var status = controller.GetStatus();

        Assert.False(status.Enabled);
        Assert.Contains("都未启用", status.Message);
    }
}

public class FlClashDetectorTests
{
    [Fact]
    public async Task CoreProcess_IsDetected()
    {
        var inventory = new FakeProcessInventory();
        inventory.Items.Add(new ProcessInfo(100, "FlClashCore", 0, DateTimeOffset.Now, false, null));

        var config = new FlClashConfig(true, true, false, 7890, null, null);
        var detector = new FlClashVpnDetector(
            inventory, NullAppLog.Instance, "PROXY", () => config);

        var controller = await detector.DetectAsync();

        Assert.IsType<FlClashVpnController>(controller);
    }

    [Fact]
    public async Task MissingProcess_ReturnsNull()
    {
        var detector = new FlClashVpnDetector(
            new FakeProcessInventory(), NullAppLog.Instance, "PROXY");

        Assert.Null(await detector.DetectAsync());
    }

    [Fact]
    public async Task Service_ReportsFlClashInsteadOfNotDetected()
    {
        var controller = new FlClashVpnController(
            new FlClashConfig(true, true, false, 7890, null, null),
            () => true);

        var service = new VpnService(
            () => new AppSettings(), NullAppLog.Instance, new FixedDetector(controller));

        var status = await service.RefreshAsync();

        Assert.True(status.Detected);
        Assert.Equal("FlClash", status.Name);
        Assert.Contains("FlClash 运行中", status.Message);
    }

    [Fact]
    public async Task SelectFastest_OnFlClash_ExplainsExternalController()
    {
        var controller = new FlClashVpnController(
            new FlClashConfig(true, true, false, 7890, null, null),
            () => true);

        var service = new VpnService(
            () => new AppSettings(), NullAppLog.Instance, new FixedDetector(controller));

        var message = await service.SelectFastestAsync();

        Assert.Contains("external-controller", message);
    }

    private sealed class FixedDetector : IVpnDetector
    {
        private readonly IVpnController _controller;

        public FixedDetector(IVpnController controller) => _controller = controller;

        public Task<IVpnController?> DetectAsync(CancellationToken ct = default)
            => Task.FromResult<IVpnController?>(_controller);
    }
}
