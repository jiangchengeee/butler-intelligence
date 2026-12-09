namespace Butler.Core.Abstractions;

/// <summary>VPN 控制抽象。Clash/FlClash 实现后续接入其本地控制 API。</summary>
public interface IVpnController
{
    Task<IReadOnlyList<string>> ListNodesAsync(CancellationToken ct = default);
    Task SelectNodeAsync(string group, string node, CancellationToken ct = default);
    Task SetEnabledAsync(bool enabled, CancellationToken ct = default);
}
