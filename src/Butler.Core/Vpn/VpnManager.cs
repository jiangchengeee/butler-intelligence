using Butler.Core.Abstractions;

namespace Butler.Core.Vpn;

/// <summary>按顺序探测多个 VPN 发现器，返回第一个识别到的控制器。</summary>
public sealed class VpnManager
{
    private readonly IReadOnlyList<IVpnDetector> _detectors;

    public VpnManager(params IVpnDetector[] detectors) => _detectors = detectors;

    public async Task<IVpnController?> ResolveAsync(CancellationToken ct = default)
    {
        foreach (var detector in _detectors)
        {
            var controller = await detector.DetectAsync(ct);
            if (controller is not null)
                return controller;
        }

        return null;
    }
}
