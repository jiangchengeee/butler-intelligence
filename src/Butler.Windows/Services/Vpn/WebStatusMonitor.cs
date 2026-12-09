using System.Net.Http;
using Butler.Core.Network;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;

namespace Butler.Windows.Services.Vpn;

/// <summary>网络探测：连续失败两次才尝试切 VPN，5 分钟冷却，避免一次抖动就折腾节点。</summary>
public sealed class WebStatusMonitor
{
    public const string DefaultProbeUrl = "https://www.gstatic.com/generate_204";

    private readonly IWebStatusDetector _probe;
    private readonly VpnService _vpn;
    private readonly Func<AppSettings> _settings;
    private readonly IAppLog _log;
    private int _failures;
    private DateTimeOffset _lastAdjust = DateTimeOffset.MinValue;

    public WebStatusMonitor(
        IWebStatusDetector probe,
        VpnService vpn,
        Func<AppSettings> settings,
        IAppLog log)
    {
        _probe = probe;
        _vpn = vpn;
        _settings = settings;
        _log = log;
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

        if (_failures < 2 || DateTimeOffset.UtcNow - _lastAdjust < TimeSpan.FromMinutes(5))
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
