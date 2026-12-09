using Butler.Core.Abstractions;

namespace Butler.Core.Vpn;

/// <summary>识别本机 VPN 软件并返回对应控制器；识别不到返回 null。</summary>
public interface IVpnDetector
{
    Task<IVpnController?> DetectAsync(CancellationToken ct = default);
}
