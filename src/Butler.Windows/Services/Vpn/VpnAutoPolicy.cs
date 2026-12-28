using System.Text.RegularExpressions;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;

namespace Butler.Windows.Services.Vpn;

/// <summary>
/// 按需 VPN：只有前台浏览器标题命中 Google/YouTube 等外网站点时才自动开，
/// 离开后一段时间自动关。默认把已经开着的 VPN 也接管（VpnAdoptExisting=true），
/// 不在外网就关掉；设为 false 时只关 Butler 自己开的，不碰手动开的 VPN。
/// 不再用 gstatic 全局探测来决定开关，避免国内网页也一直开 VPN。
/// </summary>
public sealed class VpnAutoPolicy
{
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "360se", "360chrome"
    };

    private static readonly (string Keyword, string Label)[] Sites =
    {
        ("google", "Google"),
        ("youtube", "YouTube"),
        ("twitter", "Twitter/X"),
        ("x.com", "X"),
        ("facebook", "Facebook"),
        ("instagram", "Instagram"),
        ("telegram", "Telegram"),
        ("whatsapp", "WhatsApp"),
        ("netflix", "Netflix"),
        ("spotify", "Spotify"),
        ("openai", "OpenAI"),
        ("chatgpt", "ChatGPT"),
        ("gpt", "GPT"),
        ("claude", "Claude"),
        ("anthropic", "Anthropic"),
        ("gemini", "Gemini"),
        ("perplexity", "Perplexity"),
        ("huggingface", "Hugging Face"),
        ("kaggle", "Kaggle"),
        ("colab", "Google Colab"),
        ("github", "GitHub"),
        ("wikipedia", "Wikipedia"),
        ("reddit", "Reddit"),
        ("discord", "Discord"),
        ("twitch", "Twitch"),
        ("steamcommunity", "Steam 社区"),
        ("pixiv", "Pixiv"),
        ("pinterest", "Pinterest"),
        ("tumblr", "Tumblr"),
        ("imgur", "Imgur"),
        ("quora", "Quora"),
        ("medium", "Medium"),
        ("stackoverflow", "Stack Overflow"),
        ("bbc", "BBC"),
        ("cnn", "CNN"),
        ("nytimes", "纽约时报"),
        ("bloomberg", "Bloomberg"),
        ("coursera", "Coursera"),
        ("udemy", "Udemy"),
        ("khanacademy", "可汗学院"),
        ("figma", "Figma"),
        ("notion", "Notion"),
        ("patreon", "Patreon"),
        ("dlsite", "DLsite"),
        ("fanbox", "Fanbox")
    };

    private static readonly Regex BrowserSuffix = new(
        @"\s*[-–—]\s*(Google Chrome|Microsoft Edge|Mozilla Firefox|Brave|Opera|Vivaldi)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi"
    };

    public static bool IsBrowserProcess(string? process) =>
        BrowserProcesses.Contains(ForegroundAppClassifier.Normalize(process));

    private static bool IsSensitiveSite(string? site) =>
        site is "ChatGPT" or "OpenAI" or "GPT" or "Claude" or "Anthropic" or "Gemini";

    /// <summary>当前是否在 ChatGPT/Claude 等“正在对话”的站点上（不自动换节点）。</summary>
    public bool IsSensitiveSiteActive => IsSensitiveSite(_lastSite);

    /// <summary>直连探测域名（绕过系统代理）；60 秒缓存结果。</summary>
    private async Task<bool> ProbeDirectAsync(string domain, CancellationToken ct)
    {
        lock (_directProbeCache)
        {
            if (_directProbeCache.TryGetValue(domain, out var cached)
                && DateTimeOffset.Now - cached.At < TimeSpan.FromSeconds(60))
                return cached.Reachable;
        }

        var reachable = false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, $"https://{domain}/");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            using var response = await DirectHttp.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct);
            reachable = true;
        }
        catch
        {
            reachable = false;
        }

        lock (_directProbeCache)
            _directProbeCache[domain] = (DateTimeOffset.Now, reachable);

        return reachable;
    }

    private readonly VpnService _vpn;
    private readonly Func<AppSettings> _settings;
    private readonly IAppLog _log;
    private readonly Action<string> _notify;
    private readonly Action? _refreshBrowser;

    private DateTimeOffset _lastForeignSeen = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastHealthCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBlockedOpen = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBlockedRotate = DateTimeOffset.MinValue;
    private DateTimeOffset _lastRegionFixAt = DateTimeOffset.MinValue;
    private DateTimeOffset _blockedRotateWindow = DateTimeOffset.MinValue;
    private int _blockedRotateCount;
    private readonly Dictionary<string, (DateTimeOffset At, bool Reachable)> _directProbeCache = new();

    private static readonly HttpClient DirectHttp = new(new System.Net.Http.SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(4)
    };
    private string? _lastSite;
    private string? _autoSite;
    private bool _autoEnabled;
    private bool _manualOverride;

    public VpnAutoPolicy(
        VpnService vpn,
        Func<AppSettings> settings,
        IAppLog log,
        Action<string> notify,
        Action? refreshBrowser = null)
    {
        _vpn = vpn;
        _settings = settings;
        _log = log;
        _notify = notify;
        _refreshBrowser = refreshBrowser;
    }

    /// <summary>最近 2 分钟是否停留在外网站点；只有这时才做网络探测/换节点。</summary>
    public bool IsForeignActive =>
        _lastSite is not null
        && DateTimeOffset.Now - _lastForeignSeen < TimeSpan.FromMinutes(2);

    /// <summary>用户在界面/托盘手动开或关了 VPN：之后按需策略不再接管，直到下次自动开启。</summary>
    public void MarkManualToggle(bool enabled)
    {
        _manualOverride = enabled;
        _autoEnabled = false;
        _autoSite = null;
    }

    public static string? DetectSite(ForegroundInfo foreground)
    {
        var process = ForegroundAppClassifier.Normalize(foreground.ProcessName);
        var title = (foreground.WindowTitle ?? string.Empty).Trim();

        if (!Browsers.Contains(process))
        {
            // ChatGPT 桌面版 / Codex CLI / Claude 桌面版等：按标题识别 AI 对话/编程工具。
            if (title.Length > 0)
            {
                if (Regex.IsMatch(title, "chatgpt|openai|codex", RegexOptions.IgnoreCase))
                    return "ChatGPT";
                if (Regex.IsMatch(title, "claude|anthropic", RegexOptions.IgnoreCase))
                    return "Claude";
                if (Regex.IsMatch(title, "gemini", RegexOptions.IgnoreCase))
                    return "Gemini";
            }

            if (process is "chatgpt" or "claude" or "gemini")
                return process switch
                {
                    "chatgpt" => "ChatGPT",
                    "claude" => "Claude",
                    _ => "Gemini"
                };

            return null;
        }

        if (title.Length == 0)
            return null;

        title = BrowserSuffix.Replace(title, string.Empty).Trim();

        foreach (var (keyword, label) in Sites)
        {
            if (Regex.IsMatch(
                    title,
                    $@"(?<![A-Za-z0-9]){Regex.Escape(keyword)}(?![A-Za-z0-9])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return label;
        }

        return null;
    }

    public static bool IsBlockedPageTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;

        return BlockedPagePatterns.Any(p => p.IsMatch(title));
    }

    private static readonly Regex RegionBlockedPattern = new(
        "国家/地区|所在国家|地区不支持|地区限制|not available in your country|unsupported region|unavailable in your country",
        RegexOptions.IgnoreCase);

    public static bool IsRegionBlockedTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title) && RegionBlockedPattern.IsMatch(title);

    /// <summary>标题卡在“裸域名”（页面一直没加载出来）时返回该域名，否则 null。</summary>
    public static string? BareDomainOfTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        var clean = BrowserSuffix.Replace(title, string.Empty).Trim();
        var match = BareDomainRegex.Match(clean);
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    private static readonly Regex BareDomainRegex = new(
        @"^[a-z0-9][a-z0-9.-]*\.(com|net|org|io|dev|ai|co|me|app|xyz|info|cc|tv|top|site)$",
        RegexOptions.IgnoreCase);

    private static readonly Regex[] BlockedPagePatterns =
    {
        new("无法访问此网站|无法访问互联网|此网站无法访问", RegexOptions.IgnoreCase),
        new("无法连接|连接已重置|连接超时|响应时间过长", RegexOptions.IgnoreCase),
        new("检查你的网络|检查网络", RegexOptions.IgnoreCase),
        new("ERR_CONNECTION|ERR_NAME_NOT_RESOLVED|ERR_TIMED_OUT|ERR_SSL|ERR_QUIC", RegexOptions.IgnoreCase),
        new("site can't be reached|this site can't be reached", RegexOptions.IgnoreCase),
        new("网页无法打开|无法打开此页面|隐私设置错误", RegexOptions.IgnoreCase)
    };

    /// <summary>用户主动切节点/开 VPN 后给一段按需宽限：离开外网满 VpnIdleDisableMinutes 再自动关。</summary>
    public void NoteAutoGrace()
    {
        _lastForeignSeen = DateTimeOffset.Now;
        _autoEnabled = true;
        _manualOverride = false;
    }

    /// <summary>用户明确说“打开 Google / 看 YouTube”时先开 VPN，再打开网页。</summary>
    public async Task EnsureForTextAsync(string text, CancellationToken ct = default)
    {
        if (!_settings().VpnAutoAdjust || string.IsNullOrWhiteSpace(text))
            return;

        var label = Sites
            .FirstOrDefault(site => text.Contains(site.Keyword, StringComparison.OrdinalIgnoreCase))
            .Label;

        if (label is null || _vpn.Status.Enabled)
            return;

        await EnableAsync(label, ct);
    }

    public async Task TickAsync(ForegroundInfo foreground, CancellationToken ct = default)
    {
        var settings = _settings();
        if (!settings.VpnAutoAdjust)
            return;

        var site = DetectSite(foreground);
        var now = DateTimeOffset.Now;
        var status = _vpn.Status;

        if (!status.Detected)
        {
            _autoEnabled = false;
            return;
        }

        if (site is not null)
            _lastForeignSeen = now;

        if (!string.Equals(site, _lastSite, StringComparison.OrdinalIgnoreCase))
        {
            _lastSite = site;
            _lastHealthCheck = DateTimeOffset.MinValue;
        }

        if (site is null)
        {
            // 通用兜底 1：错误页（打不开/连接被重置）。
            // 通用兜底 2：标题一直卡在“裸域名”（页面加载不出来），持续 20 秒也算需要 VPN。
            // 不用一个个网址加名单；3 分钟冷却避免反复弹。
            var bare = BareDomainOfTitle(foreground.WindowTitle);
            var blockedNow = IsBlockedPageTitle(foreground.WindowTitle);

            if (IsBrowserProcess(foreground.ProcessName) && (blockedNow || bare is not null))
            {
                // 标题卡在裸域名时，先直接探测这个域名（不走代理）：
                // 直连能通 = 只是加载慢，不开 VPN；直连不通 = 被墙，马上开。
                // 探测缓存 60 秒，避免慢页面反复探测。整个过程约 3~6 秒，不用等 25 秒。
                if (!blockedNow && bare is not null)
                {
                    var reachable = await ProbeDirectAsync(bare, ct);
                    if (reachable)
                        return;

                    // VPN 已经开着，页面只是还没加载出来：不换节点、不打断现有连接。
                    if (status.Enabled)
                        return;
                }

                if (status.Enabled)
                {
                    // 明确是错误页才考虑换区域节点；30 分钟窗口内最多换 3 次，
                    // 防止把正在用的长连接（Codex/ChatGPT 等）反复打断。
                    if (now - _blockedRotateWindow >= TimeSpan.FromMinutes(30))
                    {
                        _blockedRotateWindow = now;
                        _blockedRotateCount = 0;
                    }

                    if (_blockedRotateCount < 3 && now - _lastBlockedRotate >= TimeSpan.FromSeconds(40))
                    {
                        _lastBlockedRotate = now;
                        _blockedRotateCount++;
                        _lastForeignSeen = now; // 别在恢复期间被空闲策略关掉
                        var region = await _vpn.SelectRegionNodeAsync(null, ct);
                        _notify($"页面仍打不开，{region}。已自动刷新页面。");
                        _refreshBrowser?.Invoke();
                    }
                }
                else if (now - _lastBlockedOpen >= TimeSpan.FromMinutes(3))
                {
                    _lastBlockedOpen = now;
                    {
                        _autoEnabled = true;
                        _manualOverride = false;
                        _lastForeignSeen = DateTimeOffset.Now; // 刚刚为它开的，给足 5 分钟空闲窗口
                        var message = await _vpn.SetEnabledAsync(true, ct);
                        if (_vpn.Status.Enabled)
                        {
                            // 开启后顺手全节点测速，尽量给这个打不开的站点挑个好出口。
                            var fastest = await _vpn.SelectFastestAsync(ct);
                            _notify("检测到网页打不开（可能被墙），已自动开启 VPN"
                                    + (fastest.Contains("已切换", StringComparison.Ordinal)
                                        ? $"并{fastest[2..]}"
                                        : "")
                                    + "，然后刷新页面。");
                            _refreshBrowser?.Invoke();
                        }
                        else
                        {
                            _log.Warn($"为打不开的网页自动开 VPN 失败：{message}");
                        }
                    }
                }

                return;
            }

            // 标题没命中站点名单时，看当前程序有没有走代理的活跃连接：
            // 有就说明正在访问外网（包括没在名单里的网站、终端/IDE 里的脚本），不要自动关。
            if (status.Enabled
                && await _vpn.HasActiveProxiedTrafficAsync(foreground.ProcessName, ct))
            {
                _lastForeignSeen = now;
            }

            // 用户手动开/关过 VPN：不接管、不自动关，尊重手动选择。
            if (_manualOverride)
            {
                if (!status.Enabled)
                {
                    _manualOverride = false;
                    _autoEnabled = false;
                    _autoSite = null;
                }

                return;
            }

            if (!status.Enabled)
            {
                _autoEnabled = false;
                _autoSite = null;
            }
            else if (settings.VpnAdoptExisting)
            {
                // VPN 是开着的（包括上次遗留/手动开的），由按需策略接管：不在外网就关掉。
                _autoEnabled = true;
            }

            if (_autoEnabled
                && status.Enabled
                && settings.VpnIdleDisableMinutes > 0
                && (_lastForeignSeen == DateTimeOffset.MinValue
                    || now - _lastForeignSeen >= TimeSpan.FromMinutes(settings.VpnIdleDisableMinutes)))
            {
                _autoEnabled = false;
                _autoSite = null;
                var message = await _vpn.SetEnabledAsync(false, ct);
                if (!_vpn.Status.Enabled)
                {
                    var reason = _lastForeignSeen == DateTimeOffset.MinValue
                        ? "当前不在外网"
                        : $"离开外网站点 {settings.VpnIdleDisableMinutes} 分钟";
                    _notify($"{reason}，已自动关闭 VPN。");
                }
                else
                {
                    _log.Warn($"自动关闭 VPN 失败：{message}");
                }
            }

            return;
        }

        if (status.Enabled)
        {
            if (_autoEnabled || settings.VpnAdoptExisting)
                _autoEnabled = true;
            if (_autoEnabled)
                _autoSite = site;

            // 切到新的外网站点不再全节点测速——会打断正在用的长连接（Codex/ChatGPT 等）。
            // 只做定期健康检查：当前节点延迟超过阈值才换。
            // ChatGPT/Claude/Gemini 这类对话站点不再自动换节点，避免说完一半被打断；
            // 页面明确地区报错时才切美国节点。
            var sensitiveNow = IsSensitiveSite(site);
            if (!sensitiveNow && now - _lastHealthCheck >= TimeSpan.FromSeconds(60))
            {
                _lastHealthCheck = now;
                var health = await _vpn.EnsureHealthyAsync(ct);
                if (!string.IsNullOrWhiteSpace(health))
                    _notify(health);
            }

            // ChatGPT/Gemini 对地区敏感：香港节点不支持；页面提示地区限制或当前节点是香港时，
            // 自动切到美国节点（2 分钟冷却）。
            var regionSensitive = site is "Gemini" or "ChatGPT" or "OpenAI" or "GPT";
            var hkNode = status.Node is not null
                         && (status.Node.Contains("香港", StringComparison.Ordinal)
                             || status.Node.Contains("HK", StringComparison.OrdinalIgnoreCase));
            if (regionSensitive
                && (IsRegionBlockedTitle(foreground.WindowTitle) || hkNode)
                && now - _lastRegionFixAt >= TimeSpan.FromMinutes(2))
            {
                _lastRegionFixAt = now;
                _lastForeignSeen = now;
                var region = await _vpn.SelectRegionNodeAsync("美国", ct);
                _notify($"{site} 在部分节点（如香港）不可用，{region}；刷新页面试试。");
                _refreshBrowser?.Invoke();
            }

            return;
        }

        // FlClash 的 VPN 总开关不受 external-controller 控制，硬改 TUN 会被它改回，
        // 这里只提示一次，不反复尝试。
        if (!status.CanAutoToggle)
        {
            if (!string.Equals(_autoSite, site, StringComparison.OrdinalIgnoreCase))
            {
                _autoSite = site;
                _notify($"检测到 {site}，但 FlClash 的 VPN 开关需要你手动打开；打开后我会自动保持节点可用。");
            }

            return;
        }

        // 用户在这一轮外网访问里手动关过 VPN，就不要再自动打开。
        if (string.Equals(_autoSite, site, StringComparison.OrdinalIgnoreCase))
            return;

        if (now - _lastAttempt < TimeSpan.FromMinutes(1))
            return;

        await EnableAsync(site, ct);
    }

    private async Task EnableAsync(string site, CancellationToken ct)
    {
        _lastAttempt = DateTimeOffset.Now;
        var message = await _vpn.SetEnabledAsync(true, ct);
        if (_vpn.Status.Enabled)
        {
            _autoEnabled = true;
            _autoSite = site;
            _manualOverride = false;
            _lastHealthCheck = DateTimeOffset.Now;
            var autoSite = site;
            if (site is "Gemini" or "ChatGPT" or "OpenAI" or "GPT")
            {
                // 这些站点不支持香港等地区，直接挑美国节点。
                var region = await _vpn.SelectRegionNodeAsync("美国", ct);
                _notify($"检测到 {site}，已自动开启 VPN；{region}。如果页面已经报错，刷新一下即可。");
            }
            else
            {
                _notify($"检测到 {site}，已自动开启 VPN；如果页面已经报错，刷新一下即可。");
            }

            _autoSite = autoSite;
            var health = await _vpn.EnsureHealthyAsync(ct);
            if (!string.IsNullOrWhiteSpace(health))
                _notify(health);
        }
        else
        {
            _log.Warn($"自动开启 VPN 失败：{message}");
            if (!string.Equals(_autoSite, site, StringComparison.OrdinalIgnoreCase))
            {
                _autoSite = site;
                _notify($"检测到 {site}，但 FlClash 没有接受自动开启；请打开 FlClash 的 VPN 开关。");
            }
        }
    }
}
