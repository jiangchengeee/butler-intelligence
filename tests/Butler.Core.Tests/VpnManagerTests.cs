using Butler.Core.Abstractions;
using Butler.Core.Vpn;
using Xunit;

namespace Butler.Core.Tests;

public class VpnManagerTests
{
    [Fact]
    public async Task ReturnsFirstDetectedController()
    {
        var controller = new StubController();
        var manager = new VpnManager(new StubDetector(null), new StubDetector(controller));

        var result = await manager.ResolveAsync();

        Assert.Same(controller, result);
    }

    [Fact]
    public async Task ReturnsNull_WhenNoneDetected()
    {
        var manager = new VpnManager(new StubDetector(null));

        var result = await manager.ResolveAsync();

        Assert.Null(result);
    }

    private sealed class StubDetector : IVpnDetector
    {
        private readonly IVpnController? _controller;

        public StubDetector(IVpnController? controller) => _controller = controller;

        public Task<IVpnController?> DetectAsync(CancellationToken ct = default)
            => Task.FromResult(_controller);
    }

    private sealed class StubController : IVpnController
    {
        public Task<IReadOnlyList<string>> ListNodesAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task SelectNodeAsync(string group, string node, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
