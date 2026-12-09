using Butler.Core.Abstractions;

namespace Butler.Core.Network;

/// <summary>网页加载失败时自动开启 VPN 并切换节点，返回给用户看的提示语。</summary>
public sealed class VpnAutoAdjuster
{
    private readonly IVpnController _vpn;
    private readonly string _group;
    private int _nodeIndex = -1;

    public VpnAutoAdjuster(IVpnController vpn, string group = "PROXY")
    {
        _vpn = vpn;
        _group = group;
    }

    public async Task<string?> HandleAsync(WebStatus status, CancellationToken ct = default)
    {
        if (status != WebStatus.Failed)
            return null;

        await _vpn.SetEnabledAsync(true, ct);

        var nodes = await _vpn.ListNodesAsync(ct);
        if (nodes.Count == 0)
            return "网页加载失败，已尝试开启 VPN，但没有可用节点";

        _nodeIndex = (_nodeIndex + 1) % nodes.Count;
        var node = nodes[_nodeIndex];
        await _vpn.SelectNodeAsync(_group, node, ct);

        return $"网页加载失败，正在尝试切换到节点：{node}";
    }
}
