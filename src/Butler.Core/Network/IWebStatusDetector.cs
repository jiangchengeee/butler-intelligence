namespace Butler.Core.Network;

/// <summary>检测网页加载状态。Windows 侧可用浏览器插件 / 网络探测实现。</summary>
public interface IWebStatusDetector
{
    Task<WebStatus> CheckAsync(string url, CancellationToken ct = default);
}
