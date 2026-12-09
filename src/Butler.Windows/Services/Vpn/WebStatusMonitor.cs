using System.Net.Http;
using Butler.Core.Network;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;

namespace Butler.Windows.Services.Vpn;

/// <summary>网络探测：VPN 已开启时一次失败就尝试切到最低延迟节点，2 分钟冷却避免反复折腾。</summary>
public sealed class WebStatusMonitor
{
    public const string DefaultProbeUrl = "https://www.gstatic.com/generate_204";

    private readonly IWebStatusDetector _probe;
    private readonly VpnService _vpn;
    private readonly Func<AppSettings> _settings;
    private readonly IAppLog _log;
    private readonly Func<bool> _isForeignActive;
    private int _failures;
    private DateTimeOffset _lastAdjust = DateTimeOffset.MinValue;

    public WebStatusMonitor(
        IWebStatusDetector probe,
        VpnService vpn,
        Func<AppSettings> settings,
        IAppLog log,
        Func<bool>? isForeignActive = null)
    {
        _probe = probe;
        _vpn = vpn;
        _settings = settings;
        _log = log;
        _isForeignActive = isForeignActive ?? (() => true);
    }

    public event Action<string>? Notified;

    public async Task CheckAsync(CancellationToken ct = default)
    {
        if (!_settings().VpnAutoAdjust)
            return;

        var status = await _probe.CheckAsync(DefaultProbeUrl, ct);
        if (status == WebStatus.Ok)
        {
            _failures = 0;
            return;
        }

        _failures++;
        _log.Warn($"网络探测失败（连续 {_failures} 次）");

        // 探测是异步的：可能在 Google 页面发起、切到抖音后才返回。
        // 这时已经不在外网，绝不能因为这次失败去换节点/报“网页加载失败”。
        if (!_isForeignActive())
        {
            _failures = 0;
            _log.Info("当前已切到国内页面，忽略这次网络探测失败");
            return;
        }

        if (_failures < 1 || DateTimeOffset.UtcNow - _lastAdjust < TimeSpan.FromMinutes(2))
            return;

        _lastAdjust = DateTimeOffset.UtcNow;
        _failures = 0;
        var message = await _vpn.AutoAdjustAsync(ct);
        if (!string.IsNullOrWhiteSpace(message))
            Notified?.Invoke(message);
    }
}

public sealed class HttpWebStatusProbe : IWebStatusDetector
{
    private readonly HttpClient _http;

    public HttpWebStatusProbe(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    }

    public async Task<WebStatus> CheckAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct);
            return response.IsSuccessStatusCode ? WebStatus.Ok : WebStatus.Failed;
        }
        catch
        {
            return WebStatus.Failed;
        }
    }
}
