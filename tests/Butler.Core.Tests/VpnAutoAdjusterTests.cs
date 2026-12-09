using Butler.Core.Abstractions;
using Butler.Core.Network;
using Xunit;

namespace Butler.Core.Tests;

public class VpnAutoAdjusterTests
{
    [Fact]
    public async Task OnFailure_EnablesVpn_SwitchesNode_AndReturnsMessage()
    {
        var vpn = new FakeVpn(new[] { "节点A", "节点B" });
        var adjuster = new VpnAutoAdjuster(vpn, "PROXY");

        var message = await adjuster.HandleAsync(WebStatus.Failed);

        Assert.NotNull(message);
        Assert.Contains("节点A", message);
        Assert.True(vpn.Enabled);
        Assert.Equal("节点A", vpn.SelectedNode);
    }

    [Fact]
    public async Task OnOk_DoesNothing()
    {
        var vpn = new FakeVpn(new[] { "节点A" });
        var adjuster = new VpnAutoAdjuster(vpn, "PROXY");

        var message = await adjuster.HandleAsync(WebStatus.Ok);

        Assert.Null(message);
        Assert.False(vpn.Enabled);
        Assert.Null(vpn.SelectedNode);
    }

    [Fact]
    public async Task OnFailure_NoNodes_ReturnsNotice()
    {
        var vpn = new FakeVpn(Array.Empty<string>());
        var adjuster = new VpnAutoAdjuster(vpn, "PROXY");

        var message = await adjuster.HandleAsync(WebStatus.Failed);

        Assert.Contains("没有可用节点", message);
    }

    private sealed class FakeVpn : IVpnController
    {
        private readonly IReadOnlyList<string> _nodes;

        public FakeVpn(IReadOnlyList<string> nodes) => _nodes = nodes;

        public bool Enabled { get; private set; }
        public string? SelectedNode { get; private set; }

        public Task<IReadOnlyList<string>> ListNodesAsync(CancellationToken ct = default)
            => Task.FromResult(_nodes);

        public Task SelectNodeAsync(string group, string node, CancellationToken ct = default)
        {
            SelectedNode = node;
            return Task.CompletedTask;
        }

        public Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
        {
            Enabled = enabled;
            return Task.CompletedTask;
        }
    }
}
