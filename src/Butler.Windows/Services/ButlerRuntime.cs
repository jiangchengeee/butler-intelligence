using System.Text.Json;
using System.Text.RegularExpressions;
using Butler.Core.Mining;
using Butler.Core.Models;
using Butler.Core.Policy;
using Butler.Core.Predictors;
using Butler.Core.Services;
using Butler.Server;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;
using Butler.Windows.Services.Vpn;
using Microsoft.AspNetCore.Builder;

namespace Butler.Windows.Services;

public sealed record ChatReply(string Text, ButlerSuggestion? Suggestion = null);

/// <summary>
/// 桌面端大脑：把采集、空闲、资源、VPN、学习、建议串起来，
/// 并在进程内启动本地 HTTP API（与桌面端共享同一个 SQLite / LLM）。
/// </summary>
public sealed class ButlerRuntime : IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly IAppLog _log;
    private readonly ButlerServices _services;

    private readonly StateCatalog _catalog;
    private readonly WindowsProcessInventory _processes;
    private readonly AutostartManager _autostart;
    private readonly WindowsSystemAdapter _adapter;
    private readonly IForegroundWindowSource _foregroundSource;
    private readonly WindowSegmentTracker _segments;
    private readonly GamingDetector _gamingDetector;
    private readonly WindowsIdleDetector _idleDetector;
    private readonly IdleWatcher _idleWatcher;
    private readonly PowerPlanController _powerPlans;
    private readonly WindowsResourceMonitor _resourceMonitor;
    private readonly ResourceReclaimer _reclaimer;
    private readonly ProactiveSuggestionService _proactive;
    private readonly LearningAssistant _learning;
    private readonly StudyContentClassifier _studyClassifier;
    private readonly QuizKnowledgeService _quizKnowledge;
    private readonly VpnService _vpn;
    private readonly VpnAutoPolicy _vpnPolicy;
    private readonly WebStatusMonitor _webMonitor;
    private readonly ClashVergeSetupService _clashVergeSetup;
    private readonly LocalModelSetupService _localModel;

    private readonly object _settingsGate = new();
    private CancellationTokenSource? _cts;
    private WebApplication? _apiApp;
    private LoopScheduler? _loops;
    private bool _started;
    private bool _stopping;

    private string _lastForeground = string.Empty;
    private string _lastTitle = string.Empty;
    private string _lastLearningTitle = string.Empty;
    private bool _selfForeground;
    private DateTimeOffset _lastPredictionAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastMineAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSuggestionAt = DateTimeOffset.MinValue;
    private string? _lastSuggestionTitle;
    private DateTimeOffset _lastClashVergeSetupAttempt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastClashVergeEnsure = DateTimeOffset.MinValue;
    private bool _clashVergeSetupRunning;
    private Quiz? _pendingQuiz;
    private DateTimeOffset _pendingQuizAt = DateTimeOffset.MinValue;
    private Quiz? _preparedQuiz;
    private KnowledgeQuestion? _preparedKnowledgeQuestion;
    private string? _preparedSource;
    private DateTimeOffset _preparedAt = DateTimeOffset.MinValue;
    private DateTimeOffset _quizCardAt = DateTimeOffset.MinValue;
    private bool _explainAsked;
    private bool _preparingQuiz;
    private KnowledgeQuestion? _pendingKnowledgeQuestion;
    private DateTimeOffset _lastAutoQuizAt = DateTimeOffset.MinValue;
    private bool _studyContentActive;
    private string _studyTopicSignature = string.Empty;
    private DateTimeOffset _lastQuizResolvedAt = DateTimeOffset.MinValue;
    private StudyClassification? _studyClassification;
    private string _studyClassificationTitle = string.Empty;
    private DateTimeOffset _lastLocalModelSetupAttempt = DateTimeOffset.MinValue;
    private bool _localModelSetupRunning;
    private string? _previousPowerPlan;
    private TimeSpan _lastIdleDuration;
    private DateTimeOffset _awakeSince = DateTimeOffset.Now;
    private bool _gaming;

    public ButlerRuntime(
        AppSettings settings,
        SettingsStore settingsStore,
        IAppLog log,
        ButlerServices services)
    {
        _settings = settings;
        _settingsStore = settingsStore;
        _log = log;
        _services = services;
        log.Info(services.DeepSeek is null
            ? "DeepSeek：未配置（本地模型失败时无法兜底）"
            : "DeepSeek：已配置（本地模型出题/答题失败时兜底）");
        _catalog = new StateCatalog(settings, settingsStore);

        _processes = new WindowsProcessInventory();
        _autostart = new AutostartManager(log);
        _adapter = new WindowsSystemAdapter(log, _autostart);
        _adapter.ActionExecuted += (plan, message) =>
            _log.Info($"系统动作 {plan.Kind}({plan.Target})：{message}");

        _foregroundSource = new Win32ForegroundWindowSource();
        _segments = new WindowSegmentTracker(TimeSpan.FromMinutes(5));
        _gamingDetector = new GamingDetector(settings.GamingProcesses);
        _idleDetector = new WindowsIdleDetector();
        _idleWatcher = new IdleWatcher(TimeSpan.FromMinutes(Math.Max(1, settings.IdleMinutes)));
        _idleWatcher.IdleEntered += OnIdleEntered;
        _idleWatcher.Resumed += OnResumed;
        _awakeSince = DateTimeOffset.Now;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _powerPlans = new PowerPlanController();
        _resourceMonitor = new WindowsResourceMonitor(log);
        _reclaimer = new ResourceReclaimer(_processes, services.Store, () => Settings, log, _adapter);
        _proactive = new ProactiveSuggestionService(_autostart, _processes);
        _learning = new LearningAssistant(services.Llm, services.DeepSeek, log);
        _studyClassifier = new StudyContentClassifier(services.Llm, services.DeepSeek, log);
        _quizKnowledge = new QuizKnowledgeService(services.Llm, log, fallback: services.DeepSeek);
        _quizKnowledge.CooldownHours = Math.Max(1, settings.QuizRepeatHours);

        _vpn = new VpnService(
            () => Settings,
            log,
            new ClashVergeVpnDetector(_processes, log, settings.VpnGroup),
            new FlClashVpnDetector(_processes, log, settings.VpnGroup),
            new ConfiguredVpnDetector(() => Settings, log),
            new ClashVpnDetector(_processes, settings.VpnSecret, settings.VpnGroup, log),
            new V2rayNVpnDetector(_processes));
        _vpnPolicy = new VpnAutoPolicy(_vpn, () => Settings, log, message => AddChat("系统", message),
            () => System.Windows.Application.Current?.Dispatcher.Invoke(RefreshForegroundBrowser));
        _webMonitor = new WebStatusMonitor(
            new HttpWebStatusProbe(), _vpn, () => Settings, log,
            // 用实时前台窗口判断，避免刚切到抖音、策略循环还没刷新时误换节点。
            () => VpnAutoPolicy.DetectSite(_foregroundSource.GetForeground()) is not null);
        _webMonitor.Notified += message => Notify(message);

        _clashVergeSetup = new ClashVergeSetupService(log);
        _localModel = new LocalModelSetupService(log, () => Settings);
        _localModel.ProgressChanged += () => LocalModelStatusChanged?.Invoke();
    }

    public AppSettings Settings => _settings;
    public IReadOnlyList<StateDefinition> States => _catalog.States;
    public StateDefinition CurrentState => _catalog.Current;
    public SystemSnapshot? Snapshot { get; private set; }
    public VpnStatus VpnStatus => _vpn.Status;
    public string LocalModelStatus => _localModel.StatusText;
    public bool LocalModelPulling => _localModel.IsPulling;
    public int LocalModelPullPercent => _localModel.PullPercent;
    public event Action? LocalModelStatusChanged;
    public bool IsGaming => _gaming;
    public string ApiUrl { get; private set; } = string.Empty;
    public string LastPrediction { get; private set; } = "还在学习你的使用习惯…";
    public string ForegroundApp => _lastForeground;
    public string ForegroundTitle => _lastTitle;

    public event Action<SystemSnapshot>? SnapshotUpdated;
    public event Action<StateDefinition>? StateChanged;
    public event Action<ButlerSuggestion>? SuggestionRaised;

    /// <summary>建议卡片超时未处理（比如出题卡片 15 分钟没管），要求界面收起。</summary>
    public event Action? SuggestionExpired;
    public event Action<ChatMessage>? ChatMessageAdded;
    public event Action<VpnStatus>? VpnStatusUpdated;
    public event Action? StatePickerRequested;

    public async Task StartAsync()
    {
        if (_started)
            return;

        _started = true;
        _cts = new CancellationTokenSource();

        if (Settings.ApiEnabled)
            await StartApiAsync();

        // 启动时立刻识别一次 VPN，避免界面先显示“未识别”再等 60 秒。
        try
        {
            var vpn = await _vpn.RefreshAsync(force: true);
            VpnStatusUpdated?.Invoke(vpn);
        }
        catch (Exception ex)
        {
            _log.Warn($"启动时识别 VPN 失败：{ex.Message}");
        }

        var ct = _cts.Token;
        _lastSuggestionAt = DateTimeOffset.Now;
        _lastAutoQuizAt = DateTimeOffset.Now;
        _loops = new LoopScheduler(_log);
        _loops.Add("foreground", token => RunLoopAsync("foreground",
            TimeSpan.FromSeconds(Math.Max(2, Settings.ForegroundPollSeconds)), ForegroundTickAsync, token));
        _loops.Add("metrics", token => RunLoopAsync("metrics",
            TimeSpan.FromSeconds(Math.Max(2, Settings.MetricsPollSeconds)), MetricsTickAsync, token));
        _loops.Add("idle", token => RunLoopAsync("idle", TimeSpan.FromSeconds(15), IdleTickAsync, token));
        _loops.Add("suggestions", token => RunLoopAsync("suggestions",
            TimeSpan.FromMinutes(Math.Max(1, Settings.SuggestionIntervalMinutes)), SuggestionTickAsync, token));
        _loops.Add("vpn", token => RunLoopAsync("vpn", TimeSpan.FromSeconds(20), VpnTickAsync, token));
        _loops.Add("local-model", async token =>
        {
            await _localModel.RefreshStatusAsync(token);
            LocalModelStatusChanged?.Invoke();
        });

        AddChat("系统", "Butler 已启动，正在后台学习你的使用习惯。默认只读模式，不会擅自执行动作。");
        StateChanged?.Invoke(CurrentState);

        // 本地小模型：刷新状态；启用自动部署时，缺失就装 Ollama + 拉模型。
        _loops.Add("local-model-setup", async token =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            await _localModel.RefreshStatusAsync(token);
            LocalModelStatusChanged?.Invoke();

            if (Settings.AutoSetupLocalModel
                && DateTimeOffset.Now - _lastLocalModelSetupAttempt > TimeSpan.FromHours(6))
            {
                _lastLocalModelSetupAttempt = DateTimeOffset.Now;
                await SetupLocalModelAsync();
            }
        });

        // 首次建议不必等满一个轮询周期。
        _loops.Add("first-suggestion", async token =>
        {
            await Task.Delay(TimeSpan.FromSeconds(50), token);
            await SuggestionTickAsync(token);
        });
    }

    public async Task StopAsync()
    {
        if (!_started || _stopping)
            return;

        _stopping = true;
        ReleaseMediaAwake();
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        try
        {
            if (_cts is not null)
                _cts.Cancel();

            if (_loops is not null)
                await _loops.StopAsync(TimeSpan.FromSeconds(3));

            try
            {
                var segment = _segments.Flush(DateTimeOffset.Now);
                if (segment is not null)
                    AppendForeground(segment);
            }
            catch (Exception ex)
            {
                _log.Warn($"退出时写入前台记录失败：{ex.Message}");
            }

            if (_apiApp is not null)
            {
                try
                {
                    using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await _apiApp.StopAsync(stopCts.Token);
                }
                catch
                {
                    // 停止超时不影响退出。
                }

                await _apiApp.DisposeAsync();
                _apiApp = null;
            }

            _vpn.Dispose();
            _log.Info("Butler 已停止。");
        }
        finally
        {
            _started = false;
            _cts?.Dispose();
            _cts = null;
            if (_loops is not null)
            {
                await _loops.DisposeAsync();
                _loops = null;
            }
        }
    }

    public async Task<ChatReply> AskAsync(string input, CancellationToken ct = default)
    {
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
            return RuleReply("说点什么吧，比如「我想打游戏」。");

        // 有一道待判的自测题：先判断是不是在答题，是就判分并清掉，不是再往下走。
        if (_pendingQuiz is not null)
        {
            if (_pendingQuiz.IsMultipleChoice)
            {
                var choice = ParseChoice(text, _pendingQuiz.Options.Count);
                if (choice is not null)
                {
                    var quiz = _pendingQuiz;
                    var knowledgeQuestion = _pendingKnowledgeQuestion;
                    _pendingQuiz = null;
                    _pendingKnowledgeQuestion = null;
                    _explainAsked = false;
                    _lastAutoQuizAt = DateTimeOffset.Now;
                    MarkQuizResolved();
                    if (knowledgeQuestion is not null)
                        _quizKnowledge.RecordResult(knowledgeQuestion, choice.Value == quiz.AnswerIndex);
                    return GradeQuiz(quiz, choice.Value);
                }
            }
            else if (!IsCommandText(text))
            {
                var quiz = _pendingQuiz;
                _pendingQuiz = null;
                _explainAsked = false;
                _lastAutoQuizAt = DateTimeOffset.Now;
                MarkQuizResolved();
                return GradeQuiz(quiz, null);
            }
        }

        // 本地化整站：抓一批文章页生成题目，存本地题库。
        if (text.Contains("本地化", StringComparison.Ordinal))
        {
            var siteMatch = Regex.Match(text, @"https?://[^\s]+");
            var target = siteMatch.Success
                ? siteMatch.Value.TrimEnd('。', '，', ',', ')', '）', '"', '\'')
                : (text.Contains("小林", StringComparison.Ordinal)
                   || text.Contains("xiaolincoding", StringComparison.OrdinalIgnoreCase)
                    ? "https://xiaolincoding.com/"
                    : string.Empty);

            if (target.Length == 0)
                return RuleReply("要本地化哪个站？例如「本地化 https://xiaolincoding.com/」。");

            AddChat("Butler", $"开始本地化 {target}：抓页面 → 生成题目 → 存本地题库，可能要几分钟…");
            using var siteTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var (pages, questions, message) = await _quizKnowledge.ImportSiteAsync(
                target, 12, progress => AddChat("系统", progress), siteTimeout.Token);
            return RuleReply(message);
        }

        // 题库：出题 <网址> / 我的题库 / 随机出题
        var urlMatch = Regex.Match(text, @"https?://[^\s]+");
        if (urlMatch.Success)
        {
            var wantsImport = text.Contains("出题", StringComparison.Ordinal)
                              || text.Contains("题目", StringComparison.Ordinal)
                              || text.Contains("题库", StringComparison.Ordinal)
                              || text.Contains("导入", StringComparison.Ordinal)
                              || text.Contains("爬", StringComparison.Ordinal)
                              || text.Contains("面经", StringComparison.Ordinal);

            if (wantsImport)
            {
                var url = urlMatch.Value.TrimEnd('。', '，', ',', ')', '）', '"', '\'');
                using var importTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var (added, _, message) = await _quizKnowledge.ImportAsync(
                    url, 5, progress => AddChat("系统", progress), importTimeout.Token);

                if (added == 0)
                    return RuleReply(message);

                var first = _quizKnowledge.Sources
                    .FirstOrDefault(s => string.Equals(s.Url, url, StringComparison.OrdinalIgnoreCase))
                    ?.Questions.FirstOrDefault();

                if (first is not null)
                {
                    _pendingQuiz = ToQuiz(first);
                    _pendingQuizAt = DateTimeOffset.Now;
                    _pendingKnowledgeQuestion = first;
                    return new ChatReply(
                        $"{message}\n\n{FormatQuiz(_pendingQuiz)}" +
                        "\n\n（题目来源：本地题库；判分由 Butler 规则完成）");
                }

                return RuleReply(message);
            }
        }

        // 服务器状态 / 远程连接
        if (text.Contains("远程连接信息", StringComparison.Ordinal)
            || text.Contains("服务器信息", StringComparison.Ordinal))
            return RuleReply(RemoteAccessService.Describe());

        if (text.Contains("ubuntu", StringComparison.OrdinalIgnoreCase)
            && (text.Contains("远程", StringComparison.Ordinal)
                || text.Contains("ssh", StringComparison.OrdinalIgnoreCase)))
            return RuleReply(RemoteAccessService.UbuntuGuide);

        if (text.Contains("服务器", StringComparison.Ordinal)
            && (text.Contains("状态", StringComparison.Ordinal)
                || text.Contains("模式", StringComparison.Ordinal)
                || text.Contains("当", StringComparison.Ordinal)
                || text.Contains("远程", StringComparison.Ordinal)))
        {
            if (text.Contains("关闭", StringComparison.Ordinal)
                || text.Contains("退出", StringComparison.Ordinal))
            {
                await SwitchStateAsync("daily");
                return RuleReply("已退出服务器状态。\n\n" + RemoteAccessService.Describe());
            }

            await SwitchStateAsync("server");
            return RuleReply("已切换到「服务器」状态。\n\n" + RemoteAccessService.Describe());
        }

        if (text.Contains("开启远程", StringComparison.Ordinal)
            || (text.Contains("远程桌面", StringComparison.Ordinal) && text.Contains("开", StringComparison.Ordinal)))
        {
            var rdpOk = RemoteAccessService.SetWindowsRdp(true, out var rdpMessage);
            if (rdpOk)
                RemoteAccessService.ApplyAllowedIps(Settings.RemoteAllowedIps, out _, Settings.AllowPublicRemoteAccess);
            return RuleReply(rdpOk ? rdpMessage + "\n\n" + RemoteAccessService.Describe() : rdpMessage);
        }

        // 远程来源 IP 白名单：允许远程IP 1.2.3.4,100.64.0.0/10；说「允许远程IP 清空」恢复不限
        if (text.Contains("允许远程进行", StringComparison.Ordinal)
            || text.Contains("允许远程IP", StringComparison.OrdinalIgnoreCase)
            || text.Contains("远程白名单", StringComparison.Ordinal))
        {
            var raw = text;
            foreach (var prefix in new[] { "允许远程进行", "允许远程IP", "远程白名单" })
                raw = raw.Replace(prefix, string.Empty, StringComparison.OrdinalIgnoreCase);
            raw = raw.Trim(' ', '：', ':', '。', '，', ',');

            if (raw.Contains("清空", StringComparison.Ordinal)
                || raw.Contains("取消", StringComparison.Ordinal)
                || raw.Contains("重置", StringComparison.Ordinal))
            {
                Settings.RemoteAllowedIps = string.Empty;
                SaveSettings();
                RemoteAccessService.ApplyAllowedIps(
                    string.Empty, out var clearMessage, Settings.AllowPublicRemoteAccess);
                return RuleReply(clearMessage);
            }

            var ips = RemoteAccessService.ParseAllowedIps(raw);
            if (ips.Count == 0)
                return RuleReply("没识别到合法的 IP/CIDR。例子：「允许远程IP 1.2.3.4」或「允许远程IP 1.2.3.4,100.64.0.0/10」。");

            Settings.RemoteAllowedIps = string.Join(",", ips);
            SaveSettings();
            var ok = RemoteAccessService.ApplyAllowedIps(
                Settings.RemoteAllowedIps, out var secMessage, Settings.AllowPublicRemoteAccess);
            return RuleReply(ok ? secMessage : secMessage);
        }

        if (text.Contains("公网IP", StringComparison.OrdinalIgnoreCase)
            || text.Contains("公网ip", StringComparison.OrdinalIgnoreCase))
        {
            var publicIp = await RemoteAccessService.GetPublicIpAsync(ct);
            return RuleReply($"本机内网 IP：{RemoteAccessService.GetIPv4Addresses()}\n公网出口 IP：{publicIp}\n" +
                             "（若公网 IP 与路由器 WAN 不一致，说明在运营商 NAT 后面，端口映射用不了，建议 Tailscale/ZeroTier）");
        }

        if (text.Contains("允许公网远程", StringComparison.Ordinal)
            || text.Contains("开启公网远程", StringComparison.Ordinal)
            || text.Contains("关闭公网远程", StringComparison.Ordinal)
            || text.Contains("禁止公网远程", StringComparison.Ordinal))
        {
            var allow = text.Contains("允许", StringComparison.Ordinal)
                        || text.Contains("开启", StringComparison.Ordinal);
            Settings.AllowPublicRemoteAccess = allow;
            SaveSettings();
            RemoteAccessService.ApplyAllowedIps(
                Settings.RemoteAllowedIps, out var publicSecMessage, allow);
            return RuleReply((allow
                ? "已允许远程桌面从公网访问（仍启用 NLA + 账户锁定；建议设置来源 IP 白名单或改用 Tailscale）。\n"
                : "已禁止公网访问：远程桌面只允许局域网 + Tailscale 内网。\n") + publicSecMessage);
        }

        if (text.Contains("远程安全", StringComparison.Ordinal) || text.Contains("安全防护", StringComparison.Ordinal))
        {
            RemoteAccessService.ApplyAllowedIps(
                Settings.RemoteAllowedIps, out var remoteSecMessage, Settings.AllowPublicRemoteAccess);
            return RuleReply(remoteSecMessage + "\n" + RemoteAccessService.Describe());
        }

        if (text.Contains("关闭远程", StringComparison.Ordinal)
            || (text.Contains("远程桌面", StringComparison.Ordinal) && text.Contains("关", StringComparison.Ordinal)))
        {
            RemoteAccessService.SetWindowsRdp(false, out var rdpMessage);
            return RuleReply(rdpMessage);
        }

        // 用户声明学习主题：「我在学 C++ 继承」/「学习主题是数据库」
        if (text.StartsWith("我正在学", StringComparison.Ordinal)
            || text.StartsWith("我在学", StringComparison.Ordinal)
            || text.StartsWith("学习主题", StringComparison.Ordinal))
        {
            var topic = text
                .Replace("我正在学", string.Empty)
                .Replace("我在学", string.Empty)
                .Replace("学习主题是", string.Empty)
                .Replace("学习主题", string.Empty)
                .Trim(' ', '。', ':', '：', '，');

            if (topic.Length > 0)
            {
                Settings.StudyTopic = topic;
                SaveSettings();
                return RuleReply($"好的，学习主题记为「{topic}」。之后看课或点出题时我会优先按这个主题找题。");
            }

            return RuleReply(string.IsNullOrWhiteSpace(Settings.StudyTopic)
                ? "还没设置学习主题。可以说「我在学 C++ 继承」或「我在学数据库」。"
                : $"当前学习主题：{Settings.StudyTopic}");
        }

        // 手动让 AI 出题（不依赖题库，用于测试/兜底）。
        if (text.Contains("ai出题", StringComparison.OrdinalIgnoreCase)
            || text.Contains("AI出题", StringComparison.Ordinal)
            || text.Contains("模型出题", StringComparison.Ordinal))
        {
            AddChat("Butler", "正在让模型出一道题（可能要几十秒）…");
            var aiQuiz = await _learning.GenerateQuizAsync(QuizPromptContext(_lastLearningTitle), ct);
            if (aiQuiz is null)
            {
                return RuleReply("本地模型和 DeepSeek 都没生成出有效题目，稍后再试，或先导入课程资料：「出题 <网址>」。");
            }

            _pendingQuiz = aiQuiz;
            _pendingQuizAt = DateTimeOffset.Now;
            _pendingKnowledgeQuestion = null;
            var aiSource = _learning.LastQuizSource == "strong" ? "DeepSeek" : ModelLabel();
            return new ChatReply(
                $"{FormatQuiz(aiQuiz)}\n\n（题目由 {aiSource} 生成）");
        }

        if (text.Contains("题库", StringComparison.Ordinal) && !text.Contains("出题", StringComparison.Ordinal))
            return RuleReply(_quizKnowledge.Summary());

        if (text.Contains("随机出题", StringComparison.Ordinal) || text.Contains("来道题", StringComparison.Ordinal))
        {
            var random = await _quizKnowledge.PickForContextAsync(_lastTitle, ct)
                         ?? _quizKnowledge.RandomQuestion();
            if (random is not null)
            {
                _pendingQuiz = ToQuiz(random);
                _pendingQuizAt = DateTimeOffset.Now;
                _pendingKnowledgeQuestion = random;
                return new ChatReply(
                    $"从题库抽一道：\n\n{FormatQuiz(_pendingQuiz)}" +
                    "\n\n（题目来源：本地题库；判分由 Butler 规则完成）");
            }

            return RuleReply("题库还是空的。可以对我说「出题 <网址>」，例如「出题 https://xiaolincoding.com/interview/cpp.html」。");
        }

        // 明确提到 Google/YouTube 等外网站点时，先把 VPN 打开。
        await _vpnPolicy.EnsureForTextAsync(text, ct);

        var regionRequest = new[]
        {
            ("美国节点", "美国"), ("美国线路", "美国"), ("用美国", "美国"),
            ("日本节点", "日本"), ("日本线路", "日本"),
            ("新加坡节点", "新加坡"), ("台湾节点", "台湾"), ("香港节点", "香港")
        }.FirstOrDefault(r => text.Contains(r.Item1, StringComparison.Ordinal));

        if (!string.IsNullOrEmpty(regionRequest.Item1))
        {
            var message = await _vpn.SelectRegionNodeAsync(regionRequest.Item2, ct);
            return RuleReply(message);
        }

        if (text.Contains("换节点", StringComparison.Ordinal)
            || text.Contains("网络不好", StringComparison.Ordinal)
            || text.Contains("网络卡", StringComparison.Ordinal))
        {
            // 用户主动要节点，就同时把 VPN 打开，避免“切了节点但显示未启用”的困惑。
            var message = await SelectFastestVpnNodeAsync();
            return RuleReply(message);
        }

        if (text.Contains("开vpn", StringComparison.OrdinalIgnoreCase)
            || text.Contains("打开vpn", StringComparison.OrdinalIgnoreCase))
        {
            return RuleReply(await _vpn.SetEnabledAsync(true, ct));
        }

        if (text.Contains("关vpn", StringComparison.OrdinalIgnoreCase)
            || text.Contains("关闭vpn", StringComparison.OrdinalIgnoreCase))
        {
            return RuleReply(await _vpn.SetEnabledAsync(false, ct));
        }

        if (text.Contains("clash", StringComparison.OrdinalIgnoreCase)
            && (text.Contains("装", StringComparison.Ordinal) || text.Contains("安装", StringComparison.Ordinal)))
        {
            if (_clashVergeSetupRunning)
                return RuleReply("正在安装 Clash Verge，稍等。");
            if (_clashVergeSetup.IsInstalled())
                return RuleReply("Clash Verge 已经安装。");

            _clashVergeSetupRunning = true;
            try
            {
                var outcome = await _clashVergeSetup.EnsureSetupAsync(
                    installAllowed: true,
                    progress: message => AddChat("系统", message),
                    ct);
                if (outcome == ClashVergeSetupOutcome.Installed)
                {
                    await ApplyClashVergeSettingsAsync(ct);
                    return RuleReply("Clash Verge 已装好，FlClash 配置已迁移。");
                }

                return RuleReply("安装没有完成，看上面的提示。");
            }
            finally
            {
                _clashVergeSetupRunning = false;
            }
        }

        if (text.StartsWith("打开", StringComparison.Ordinal))
            return OpenCommand(text[2..].Trim());

        if (text.Contains("关机", StringComparison.Ordinal))
            return ConfirmAction("关机", new ButlerAction("shutdown", "shutdown"));

        if (text.Contains("重启", StringComparison.Ordinal))
            return ConfirmAction("重启", new ButlerAction("shutdown", "restart"));

        if (text.Contains("锁屏", StringComparison.Ordinal))
            return ConfirmAction("锁屏", new ButlerAction("shutdown", "lock"));

        if (text.Contains("清理", StringComparison.Ordinal) || text.Contains("缓存", StringComparison.Ordinal))
            return ConfirmAction("清理缓存", new ButlerAction("clean_cache", "all"));

        if (IsClarification(text))
        {
            return RuleReply(
                "简单说：我是帮你管 Windows 的管家。\n\n" +
                "能做的事：开/关 VPN、切节点、切游戏/学习/工作/休息、清缓存、" +
                "关长期没用的后台程序，以及记录习惯后给建议。\n\n" +
                "你直接说「我想学习」「清理缓存」「网络不好」就行。");
        }

        if (IsGreeting(text))
        {
            return RuleReply(
                "你好呀，我是 Butler。想做什么直接说就行：\n\n" +
                "• 开/关 VPN、换节点\n" +
                "• 切状态：「我想学习」「我想打游戏」\n" +
                "• 「清理缓存」「打开 B 站」\n" +
                "• 问「你能干什么」我给你完整列一遍。");
        }

        if (IsSelfIntroQuestion(text))
        {
            return RuleReply(
                "我是 Butler，一个本地 Windows 智能管家。\n\n" +
                "我能：\n" +
                "1. 按需开关 VPN、切最低延迟节点；\n" +
                "2. 切换游戏、学习、工作、休息状态；\n" +
                "3. 清理缓存、关闭长期没用的后台程序（默认只读，执行前确认）；\n" +
                "4. 记录你的使用习惯，先安静学习，学够了再给建议。\n\n" +
                "你可以直接说：「我想学习」「打开 B 站」「清理缓存」「网络不好」。");
        }

        if (text.Contains("节点", StringComparison.Ordinal))
            return RuleReply($"VPN 状态：{_vpn.Status.Message}。你可以在托盘菜单里让我测速并切换最低延迟节点。");

        if (text.Contains("VPN", StringComparison.OrdinalIgnoreCase))
            return RuleReply($"VPN 状态：{_vpn.Status.Message}");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        // 提问（“C++ 有哪些特性”“现在几点”）不是切状态请求，直接交给聊天模型回答。
        if (!LooksLikeQuestion(text))
        {
            try
            {
                var states = _catalog.States.Select(_catalog.ToCore).ToList();
                var intent = await new IntentService(_services.Llm).ResolveAsync(text, states, timeout.Token);
                if (intent is not null)
                {
                    var state = _catalog.States.FirstOrDefault(s => s.Id == intent.StateId);
                    if (state is null)
                        return RuleReply("我识别到了状态，但找不到它的定义。");

                    if (state.Id == CurrentState.Id)
                        return RuleReply($"你已经在「{state.Name}」状态了。");

                    return new ChatReply(
                        $"听起来你想进入「{state.Name}」。点下面的按钮确认切换。\n\n（来源：Butler 规则）",
                        new ButlerSuggestion(
                            ButlerSuggestionKind.SwitchState,
                            $"切换到「{state.Name}」",
                            state.Description,
                            null,
                            0.9,
                            RiskLevel.Low,
                            state.Id));
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"意图识别失败：{ex.Message}");
            }
        }

        var reply = await TryChatAsync(text, timeout.Token);
        if (!string.IsNullOrWhiteSpace(reply))
        {
            var localReady = _localModel.StatusText.Contains("就绪", StringComparison.Ordinal);
            var deepSeekReady = !string.IsNullOrWhiteSpace(Settings.DeepSeekApiKey)
                               || !string.IsNullOrWhiteSpace(
                                   Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY"));
            var source = localReady
                ? "本地模型 qwen2.5:3b"
                : deepSeekReady
                    ? "DeepSeek"
                    : "规则（未接入模型）";
            return new ChatReply(WithSource(reply, source));
        }

        return new ChatReply(
            WithSource(
                "我还没完全听懂。你可以说「我想学习」「打开 B 站」「清理缓存」，" +
                "或者直接说「关机」——不过关机需要你二次确认。",
                "Butler 规则"));
    }

    public async Task<bool> ExecuteSuggestionAsync(
        ButlerSuggestion suggestion,
        bool confirmed = false)
    {
        switch (suggestion.Kind)
        {
            case ButlerSuggestionKind.SwitchState when suggestion.Payload is not null:
                return await SwitchStateAsync(suggestion.Payload, confirmed);

            case ButlerSuggestionKind.AddState when suggestion.Payload is not null:
                return AddSuggestedState(suggestion.Payload);

            case ButlerSuggestionKind.LearningHint:
                var hint = await _learning.GenerateHintAsync(suggestion.Payload ?? _lastTitle);
                AddChat("Butler", hint);
                return true;

            case ButlerSuggestionKind.QuizExplain:
                if (_pendingQuiz is null)
                {
                    AddChat("Butler", "现在没有待答的题。\n\n（来源：Butler 规则）");
                    return true;
                }

                var explained = _pendingQuiz;
                _pendingQuiz = null;
                _pendingKnowledgeQuestion = null;
                _explainAsked = false;
                _lastAutoQuizAt = DateTimeOffset.Now;
                MarkQuizResolved();

                var answerLine = explained.IsMultipleChoice
                                 && explained.AnswerIndex is { } idx
                                 && idx >= 0 && idx < explained.Options.Count
                    ? $"正确答案是 {idx + 1}. {explained.Options[idx]}"
                    : "参考答案";
                AddChat("Butler",
                    $"{answerLine}\n\n解析：{explained.Explanation ?? "（无解析）"}\n\n（来源：Butler 规则）");
                return true;

            case ButlerSuggestionKind.LearningQuiz:
                // 已经预生成好：点确认立刻显示，不用再等。
                if (_preparedQuiz is not null
                    && _pendingQuiz is null
                    && DateTimeOffset.Now - _preparedAt < TimeSpan.FromMinutes(30))
                {
                    var prepared = _preparedQuiz;
                    var preparedKnowledge = _preparedKnowledgeQuestion;
                    var preparedSource = _preparedSource ?? "本地题库";
                    _preparedQuiz = null;
                    _preparedKnowledgeQuestion = null;
                    _preparedSource = null;
                    _quizCardAt = DateTimeOffset.MinValue;
                    _pendingQuiz = prepared;
                    _pendingQuizAt = DateTimeOffset.Now;
                    _pendingKnowledgeQuestion = preparedKnowledge;
                    AddChat("Butler",
                        $"{FormatQuiz(prepared)}\n\n（题目来源：{preparedSource}；判分由 Butler 规则完成）");
                    return true;
                }

                // 先查本地题库；题库没有匹配时，按当前学科主题让模型现场出题（不再凭空编无关题）。
                // 用建议里带的课程标题：点卡片时前台已经变成 Butler 自己，_lastTitle 不可靠。
                var quizContext = !string.IsNullOrWhiteSpace(suggestion.Payload)
                    ? suggestion.Payload
                    : (_lastLearningTitle.Length > 0 ? _lastLearningTitle : _lastTitle);
                var known = await _quizKnowledge.PickForContextAsync(QuizContext(quizContext), CancellationToken.None);
                if (known is null)
                {
                    AddChat("Butler", $"题库没有匹配的题，正在让本地模型出一道（无效会自动改用 DeepSeek，可能要几十秒）…");
                    var generated = await _learning.GenerateQuizAsync(QuizPromptContext(quizContext), CancellationToken.None);
                    if (generated is null)
                    {
                        AddChat("Butler",
                            "本地模型和 DeepSeek 都没生成出合格题目（内容不足或拒答）。\n\n" +
                            "建议把课程资料导入题库：「出题 <网址>」。\n\n" +
                            "（来源：Butler 规则）");
                        return true;
                    }

                    _pendingQuiz = generated;
                    _pendingQuizAt = DateTimeOffset.Now;
                    _pendingKnowledgeQuestion = null;
                    var generatedBy = _learning.LastQuizSource == "strong" ? "DeepSeek" : ModelLabel();
                    AddChat("Butler",
                        $"{FormatQuiz(generated)}\n\n（题目由 {generatedBy} 生成）");
                    return true;
                }

                var quiz = ToQuiz(known);
                _pendingQuiz = quiz;
                _pendingQuizAt = DateTimeOffset.Now;
                _pendingKnowledgeQuestion = known;
                AddChat("Butler",
                    $"{FormatQuiz(quiz)}\n\n（题目来源：本地题库；判分由 Butler 规则完成）");
                return true;

            case ButlerSuggestionKind.Resume:
                StatePickerRequested?.Invoke();
                return true;

            default:
                if (suggestion.Action is null)
                    return false;
                return await ExecuteActionAsync(suggestion.Action, confirmed);
        }
    }

    public async Task<bool> ExecuteActionAsync(ButlerAction action, bool confirmed = false)
    {
        var plan = SystemActionPlanner.Plan(action);
        if (plan.Risk == RiskLevel.High && !confirmed)
        {
            AddChat("系统", $"「{action.Type}」是高危动作，需要你确认后才能执行。");
            return false;
        }

        var ok = _adapter.TryExecute(action, out var message);
        AddChat("系统", message);

        if (ok)
        {
            if (string.Equals(action.Type, "close_app", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(action.Payload))
            {
                SuppressCloseApp(action.Payload);
            }

            _services.Store.Append(new BehaviorEvent(
                DateTimeOffset.Now, CurrentState.Id, action.Type, action.Payload,
                string.IsNullOrWhiteSpace(_lastForeground) ? null : _lastForeground, 0));
        }

        await Task.CompletedTask;
        return ok;
    }

    public async Task<bool> SwitchStateAsync(string stateId, bool confirmed = false)
    {
        StateDefinition state;
        var previousStateId = CurrentState.Id;
        try
        {
            state = _catalog.SwitchTo(stateId);
        }
        catch (Exception ex)
        {
            AddChat("系统", ex.Message);
            return false;
        }

        // 离开服务器状态时自动关闭 Windows 远程桌面，减少暴露面。
        if (previousStateId == "server" && state.Id != "server")
        {
            if (RemoteAccessService.SetWindowsRdp(false, out var offMessage))
                AddChat("系统", offMessage);
            else
                _log.Warn($"离开服务器状态时关闭远程桌面失败：{offMessage}");
        }

        var executed = 0;
        var skipped = 0;
        foreach (var action in state.Sequence)
        {
            var plan = SystemActionPlanner.Plan(action);
            if (plan.Risk == RiskLevel.High && !confirmed)
            {
                skipped++;
                continue;
            }

            if (_adapter.TryExecute(action, out var message))
                executed++;
            else
                _log.Warn($"状态 {state.Id} 的动作 {action.Type} 未成功：{message}");

            _services.Store.Append(new BehaviorEvent(
                DateTimeOffset.Now, state.Id, action.Type, action.Payload,
                string.IsNullOrWhiteSpace(_lastForeground) ? null : _lastForeground, 0));
        }

        if (state.Id == "game")
            _services.Llm.IsGaming = true;
        else if (!_gaming)
            _services.Llm.IsGaming = false;

        var text = $"已切换到「{state.Name}」，执行 {executed} 个动作"
                   + (skipped > 0 ? $"，跳过 {skipped} 个高风险动作（需要单独确认）。" : "。");
        AddChat("Butler", text);
        StateChanged?.Invoke(state);

        // 服务器状态：套用来源 IP 限制（默认只允许局域网 + Tailscale）。
        if (state.Id == "server")
        {
            if (RemoteAccessService.ApplyAllowedIps(
                    Settings.RemoteAllowedIps, out var remoteSecMessage,
                    Settings.AllowPublicRemoteAccess))
                AddChat("系统", remoteSecMessage);
            else
                _log.Warn(remoteSecMessage);
        }

        // 刚进入学习状态时先计时，看完一节再出题，避免一打开就弹题。
        if (state.Id == "study")
            _lastAutoQuizAt = DateTimeOffset.Now;

        // 工作/游戏/学习状态立即进入不休眠；切走时恢复。
        UpdateMediaAwake();

        await Task.CompletedTask;
        return true;
    }

    public bool AddSuggestedState(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return false;

        if (_catalog.States.Any(s => string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            return false;

        var state = new StateDefinition(
            StateCatalog.NewCustomId(),
            trimmed,
            "由行为挖掘发现的候选状态（用户确认添加），可在后续版本继续补充操作序列。",
            new List<ButlerAction>());

        if (!_catalog.AddCustom(state))
            return false;

        AddChat("Butler",
            $"已添加状态「{trimmed}」。它目前没有操作序列，切换过去只会是一个空状态；" +
            "需要的话在设置里给它补动作，或者直接忽略它。");
        return true;
    }

    public async Task<string> SelectFastestVpnNodeAsync()
    {
        var message = await _vpn.SelectFastestAsync();
        if (!_vpn.Status.Enabled)
        {
            // 用户要节点 → 顺手把 VPN 打开；按需模式，离开外网 5 分钟后会自动关。
            await _vpn.SetEnabledAsync(true);
            _vpnPolicy.NoteAutoGrace();
            message += "\nVPN 已同时开启（按需模式：离开外网 5 分钟后会自动关闭）。";
        }

        AddChat("系统", message);
        return message;
    }

    public async Task<string> SetVpnEnabledAsync(bool enabled)
    {
        _vpnPolicy.MarkManualToggle(enabled);
        var message = await _vpn.SetEnabledAsync(enabled);
        if (enabled)
            message += "\n手动模式：离开外网也不会自动关。";
        AddChat("系统", message);
        return message;
    }

    public bool SetAutostart(bool enabled)
    {
        var ok = _autostart.SetEnabled(enabled);
        if (!ok)
            return false;

        lock (_settingsGate)
        {
            Settings.AutoStart = enabled;
            SaveSettings();
        }

        return true;
    }

    public void UpdateSettings(Action<AppSettings> update)
    {
        lock (_settingsGate)
        {
            update(Settings);
            SaveSettings();
        }
    }

    public void SaveSettings()
    {
        lock (_settingsGate)
        {
            _settingsStore.Save(Settings);
        }
    }

    public void Notify(string message) => AddChat("Butler", message);

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _services.Dispose();
    }

    private async Task StartApiAsync()
    {
        var startPort = Math.Clamp(Settings.ApiPort, 1024, 65535);
        for (var port = startPort; port < Math.Min(startPort + 10, 65535); port++)
        {
            WebApplication? app = null;
            try
            {
                app = ButlerApiHost.Create(_services, $"http://127.0.0.1:{port}");
                await app.StartAsync();
                _apiApp = app;
                ApiUrl = $"http://127.0.0.1:{port}";
                _log.Info($"本地 API 已启动：{ApiUrl}");
                return;
            }
            catch (Exception ex)
            {
                _log.Warn($"端口 {port} 启动 API 失败：{ex.Message}");
                if (app is not null)
                {
                    try { await app.DisposeAsync(); } catch { }
                }
            }
        }

        _log.Error("本地 API 启动失败：连续端口都被占用。");
    }

    private async Task RunLoopAsync(
        string name,
        TimeSpan interval,
        Func<CancellationToken, Task> body,
        CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            try
            {
                await body(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.Error($"后台循环 {name} 出错", ex);
            }
        }
    }

    private async Task ForegroundTickAsync(CancellationToken ct)
    {
        var info = _foregroundSource.GetForeground();
        var now = DateTimeOffset.Now;

        // Butler 自身和 VPN/代理客户端属于基础设施，不算“用户在使用某个程序”，不进入行为学习。
        var isSelf = ProcessSafety.IsButlerProcess(info.ProcessName, info.ProcessId);
        var isVpn = ProcessSafety.IsVpnProcess(info.ProcessName);
        if (isSelf || isVpn)
        {
            if (!_selfForeground)
            {
                var selfSegment = _segments.Flush(now);
                if (selfSegment is not null)
                    AppendForeground(selfSegment);
                _segments.Reset();
                _selfForeground = true;
            }

            _lastForeground = isSelf ? "Butler" : info.ProcessName;
            _lastTitle = isSelf ? "管家自身（不参与学习）" : "VPN 工具（不参与学习）";
            await _vpnPolicy.TickAsync(info, ct);
            return;
        }

        _selfForeground = false;

        var segment = _segments.Tick(now, info);
        if (segment is not null)
            AppendForeground(segment);

        UpdateForeground(info, now);
        await _vpnPolicy.TickAsync(info, ct);

        var idle = _idleDetector.GetIdleDuration();
        foreach (var learningEvent in _learning.Observe(now, info, idle))
            HandleLearningEvent(learningEvent);

        var category = ForegroundAppClassifier.Classify(info.ProcessName, info.WindowTitle).Category;
        var inStudyState = string.Equals(CurrentState.Id, "study", StringComparison.OrdinalIgnoreCase);

        // 学习状态下，只要当前内容确实与学习相关就准备出题。
        // 不再要求“最近有键鼠输入”，也不再单独判断游戏（标题无关自然会被过滤）。
        var studyRelevant = inStudyState && IsStudyRelevant(category, info.WindowTitle);

        // 关键词认不出来时让模型判断（换学科/换说法不用再改词表）。
        if (inStudyState
            && !studyRelevant
            && category != ForegroundCategory.Game
            && Settings.AutoStudyClassify
            && !string.IsNullOrWhiteSpace(info.WindowTitle))
        {
            var classification = await _studyClassifier.ClassifyAsync(info.WindowTitle, ct);
            if (classification.IsStudy)
            {
                studyRelevant = true;
                _studyClassification = classification;
                _studyClassificationTitle = info.WindowTitle;
            }
        }

        if (studyRelevant)
        {
            var signature = QuizKnowledgeService.TopicSignature(info.WindowTitle);
            if (!_studyContentActive
                || (signature.Length > 0
                    && !string.Equals(signature, _studyTopicSignature, StringComparison.Ordinal)))
            {
                // 刚开始看新的学习内容：从此刻重新计 15 分钟，避免一打开课程就推题。
                _studyContentActive = true;
                _studyTopicSignature = signature;
                _lastAutoQuizAt = now;
                _log.Info($"开始学习计时：{Trim(info.WindowTitle)}");
            }

            _ = PrepareAutoQuizAsync(now, info.WindowTitle, force: false);
        }
        else if (_studyContentActive)
        {
            // 离开学习内容（刷视频/切走）：计时清零，回来重新计。
            _studyContentActive = false;
            _studyTopicSignature = string.Empty;
            _lastAutoQuizAt = now;
            _log.Info("离开学习内容，出题计时重置。");
        }

        // 出题卡片 15 分钟没处理就自动收起，并作废预生成的题目。
        CheckQuizCardExpiry(now);

        // 看视频时阻止关屏/睡眠。
        UpdateMediaAwake();

        await Task.CompletedTask;
    }

    private async Task MetricsTickAsync(CancellationToken ct)
    {
        Snapshot = _resourceMonitor.Sample();
        SnapshotUpdated?.Invoke(Snapshot);

        var vpn = _vpn.Status;
        VpnStatusUpdated?.Invoke(vpn);

        await Task.CompletedTask;
    }

    private async Task IdleTickAsync(CancellationToken ct)
    {
        _idleWatcher.Tick(_idleDetector.GetIdleDuration());

        // 出题卡片到期也在这里检查：Butler 自己在前台时前台循环会提前返回，靠这个兜底。
        CheckQuizCardExpiry(DateTimeOffset.Now);
        CheckPendingQuiz(DateTimeOffset.Now);
        UpdateMediaAwake();

        await Task.CompletedTask;
    }

    private void CheckQuizCardExpiry(DateTimeOffset now)
    {
        if (_quizCardAt == DateTimeOffset.MinValue)
            return;
        if (now - _quizCardAt < TimeSpan.FromMinutes(Math.Max(1, Settings.QuizCardMinutes)))
            return;

        _quizCardAt = DateTimeOffset.MinValue;
        _preparedQuiz = null;
        _preparedKnowledgeQuestion = null;
        _preparedSource = null;
        _lastAutoQuizAt = DateTimeOffset.Now;
        MarkQuizResolved();
        SuggestionExpired?.Invoke();
        _log.Info($"出题卡片 {Settings.QuizCardMinutes} 分钟未处理，已自动收起。");
    }

    /// <summary>待答题超过一段时间没回答：先问要不要看解析；15 分钟仍无操作就放弃并重置出题计时。</summary>
    private void CheckPendingQuiz(DateTimeOffset now)
    {
        if (_pendingQuiz is null)
        {
            _explainAsked = false;
            return;
        }

        var age = now - _pendingQuizAt;
        if (!_explainAsked
            && age >= TimeSpan.FromMinutes(Math.Max(1, Settings.QuizExplainMinutes)))
        {
            _explainAsked = true;
            RaiseSuggestion(new ButlerSuggestion(
                ButlerSuggestionKind.QuizExplain,
                "这道题要不要看解析？",
                "回复答案可以判分；点「看解析」直接看正确答案和解析。",
                null,
                0.7,
                RiskLevel.Low));
        }

        if (age >= TimeSpan.FromMinutes(Math.Max(1, Settings.QuizPendingMinutes)))
        {
            _pendingQuiz = null;
            _pendingKnowledgeQuestion = null;
            _explainAsked = false;
            _lastAutoQuizAt = now;
            MarkQuizResolved();
            SuggestionExpired?.Invoke();
            AddChat("Butler",
                "这道题超过 " + Settings.QuizPendingMinutes + " 分钟没作答，先跳过了；过一会儿再出下一题。\n\n" +
                "（来源：Butler 规则）");
            _log.Info($"待答题 {Settings.QuizPendingMinutes} 分钟未作答，已跳过并重置出题计时。");
        }
    }

    private async Task SuggestionTickAsync(CancellationToken ct)
    {
        // 启动后先给用户 45 秒安静时间。
        if (DateTimeOffset.Now - _lastSuggestionAt < TimeSpan.FromSeconds(45))
            return;

        var now = DateTimeOffset.Now;
        var events = _services.Store.GetAll();

        // 刚开始用/刚装好先安静学习，不急着“建议这个建议那个”。
        if (IsLearningWarmup(now, events))
            return;

        var proactive = _proactive.Generate(events, now, CurrentState.Name)
            .FirstOrDefault(s => !IsDismissed(s) && !IsSuppressedClose(s));
        if (proactive is not null)
        {
            RaiseSuggestion(proactive);
            return;
        }

        var startupNames = _autostart.GetStartupItems()
            .Select(i => AutostartManager.ExtractExecutableName(i.Command))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Cast<string>()
            .ToArray();

        var resource = _reclaimer.Scan(now, _lastForeground, startupNames)
            .FirstOrDefault(s => !IsDismissed(s) && !IsSuppressedClose(s));
        if (resource is not null)
        {
            RaiseSuggestion(resource);
            return;
        }

        if (now - _lastMineAt >= TimeSpan.FromMinutes(30))
            MineCandidate(events, now);

        await Task.CompletedTask;
    }

    private async Task VpnTickAsync(CancellationToken ct)
    {
        var status = await _vpn.RefreshAsync(force: false, ct);
        VpnStatusUpdated?.Invoke(status);

        // 检测到 FlClash 而没装 Clash Verge 时，自动装好并迁移配置。
        await TryAutoSetupClashVergeAsync(status, ct);

        // 只有 VPN 已经开着时才做“失败换节点”，VPN 关闭时交给按需策略决定是否开，
        // 避免国内网页访问 gstatic 失败就误开 VPN。
        // 只有正在看外网站点时才做网络探测/换节点；看抖音等国内页面不折腾节点。
        // ChatGPT/Claude 等对话站点不自动换节点，避免打断正在进行的对话。
        if (status.Detected && status.Enabled && Settings.VpnAutoAdjust && _vpnPolicy.IsForeignActive
            && !_vpnPolicy.IsSensitiveSiteActive)
            await _webMonitor.CheckAsync(ct);
    }

    private async Task TryAutoSetupClashVergeAsync(VpnStatus status, CancellationToken ct)
    {
        if (_clashVergeSetupRunning || !Settings.ClashVergeAutoSetup)
            return;

        // 已安装：开机场景——Clash Verge 没自启/被 FlClash 抢了控制权，就拉回来。
        if (_clashVergeSetup.IsInstalled())
        {
            if (DateTimeOffset.Now - _lastClashVergeEnsure < TimeSpan.FromMinutes(10))
                return;

            _lastClashVergeEnsure = DateTimeOffset.Now;
            _clashVergeSetupRunning = true;
            try
            {
                var preferred = await _clashVergeSetup.EnsurePreferredAsync(
                    progress: message => AddChat("系统", message),
                    ct);
                if (preferred)
                    await _vpn.RefreshAsync(force: true, ct);
            }
            catch (Exception ex)
            {
                _log.Error("确保 Clash Verge 接管 VPN 失败", ex);
            }
            finally
            {
                _clashVergeSetupRunning = false;
            }

            return;
        }

        if (DateTimeOffset.Now - _lastClashVergeSetupAttempt < TimeSpan.FromHours(12))
            return;

        var flClashInUse = status.Detected && string.Equals(status.Name, "FlClash", StringComparison.OrdinalIgnoreCase);
        if (!flClashInUse && !_clashVergeSetup.IsFlClashPresent())
            return;

        _lastClashVergeSetupAttempt = DateTimeOffset.Now;
        _clashVergeSetupRunning = true;
        AddChat("系统", "检测到你在用 FlClash。Butler 的自动开关只支持 Clash Verge，正在自动安装并配置（弹出 UAC 授权框时请点「是」）…");
        try
        {
            var outcome = await _clashVergeSetup.EnsureSetupAsync(
                installAllowed: true,
                progress: message => AddChat("系统", message),
                ct);

            if (outcome == ClashVergeSetupOutcome.Installed)
            {
                await ApplyClashVergeSettingsAsync(ct);
                AddChat("系统", "Clash Verge 已装好，FlClash 的订阅配置已迁移过去，FlClash 已关闭。之后会按需自动开关 VPN。");
            }
        }
        catch (Exception ex)
        {
            _log.Error("自动安装 Clash Verge 失败", ex);
            AddChat("系统", $"自动安装 Clash Verge 失败：{ex.Message}");
        }
        finally
        {
            _clashVergeSetupRunning = false;
        }
    }

    private async Task ApplyClashVergeSettingsAsync(CancellationToken ct)
    {        var config = ClashVergeConfigReader.Read();
        lock (_settingsGate)
        {
            Settings.VpnControllerUrl = config.ControllerUrl;
            Settings.VpnSecret = config.Secret ?? Settings.VpnSecret;
            if (string.IsNullOrWhiteSpace(Settings.VpnGroup))
                Settings.VpnGroup = "节点选择";
            SaveSettings();
        }

        _clashVergeSetup.StopFlClash();
        await _vpn.RefreshAsync(force: true, ct);
    }

    /// <summary>部署/检查本地小模型：缺 Ollama 就装，服务没起就起，模型没下载就拉。</summary>
    public async Task SetupLocalModelAsync(bool installAllowed = true, bool pullAllowed = true)
    {
        if (_localModelSetupRunning)
            return;

        _localModelSetupRunning = true;
        try
        {
            var message = await _localModel.EnsureAsync(
                installAllowed, pullAllowed,
                progress => AddChat("系统", progress),
                CancellationToken.None);
            LocalModelStatusChanged?.Invoke();
            AddChat("系统", $"本地模型：{message}");
        }
        catch (Exception ex)
        {
            _log.Error("本地模型部署失败", ex);
            AddChat("系统", $"本地模型部署失败：{ex.Message}");
        }
        finally
        {
            _localModelSetupRunning = false;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(System.IntPtr hWnd);

    /// <summary>把当前前台浏览器拉回前台并按 F5，帮用户刷新被墙的页面。</summary>
    private void RefreshForegroundBrowser()
    {
        try
        {
            var info = _foregroundSource.GetForeground();
            System.Diagnostics.Process? proc = null;
            if (info.ProcessId > 0)
                proc = System.Diagnostics.Process.GetProcessById(info.ProcessId);

            if (proc is not null && proc.MainWindowHandle != IntPtr.Zero)
            {
                SetForegroundWindow(proc.MainWindowHandle);
                System.Threading.Thread.Sleep(150);
                System.Windows.Forms.SendKeys.SendWait("{F5}");
            }
        }
        catch
        {
            // 刷新失败就靠用户手动 F5。
        }
    }

    private void UpdateForeground(ForegroundInfo info, DateTimeOffset now)
    {
        var name = ForegroundAppClassifier.Normalize(info.ProcessName);
        var changed = !string.Equals(name, _lastForeground, StringComparison.OrdinalIgnoreCase);

        if (changed)
        {
            _lastForeground = name;
            _lastTitle = info.WindowTitle;
            _lastLearningTitle = info.WindowTitle;
            _ = Task.Run(() => RaisePredictionIfPossible(now));
        }
        else if (!string.IsNullOrWhiteSpace(info.WindowTitle))
        {
            _lastTitle = info.WindowTitle;
            _lastLearningTitle = info.WindowTitle;
        }

        var gaming = _gamingDetector.IsGaming(info.ProcessName, info.WindowTitle);
        if (gaming != _gaming)
            SetGaming(gaming, info);
    }

    private void AppendForeground(WindowSegment segment)
    {
        if (segment.Duration < TimeSpan.FromSeconds(1))
            return;

        // 兜底：即使调用方没拦住，也不把 Butler 自己或 VPN 客户端写进行为库。
        if (ProcessSafety.IsButlerProcess(segment.Info.ProcessName, segment.Info.ProcessId)
            || ProcessSafety.IsVpnProcess(segment.Info.ProcessName))
            return;

        var title = segment.Info.WindowTitle;
        if (title.Length > 200)
            title = title[..200];

        _services.Store.Append(new BehaviorEvent(
            segment.End,
            CurrentState.Id,
            "foreground",
            title,
            ForegroundAppClassifier.Normalize(segment.Info.ProcessName),
            (long)segment.Duration.TotalMilliseconds));
    }

    private void SetGaming(bool gaming, ForegroundInfo info)
    {
        _gaming = gaming;
        _services.Llm.IsGaming = gaming;

        if (gaming)
        {
            _services.Store.Append(new BehaviorEvent(
                DateTimeOffset.Now, CurrentState.Id, "gaming", info.WindowTitle,
                ForegroundAppClassifier.Normalize(info.ProcessName), 0));

            _adapter.TryExecute(
                new ButlerAction("set_system", "power_plan=high_performance"), out _);

            AddChat("系统", $"检测到游戏「{info.WindowTitle}」：已切高性能电源、卸载本地模型，把显存让给游戏。");
            _log.Info($"进入游戏状态：{info.ProcessName} / {info.WindowTitle}");
        }
        else
        {
            AddChat("系统", "游戏结束，恢复本地模型优先。");
            _log.Info("离开游戏状态。");
        }
    }

    private void RaisePredictionIfPossible(DateTimeOffset now)
    {
        if (now - _lastPredictionAt < TimeSpan.FromMinutes(2))
            return;

        try
        {
            var events = _services.Store.GetAll();
            var symbols = events
                .Where(e => e.ActionType is not ("foreground" or "idle" or "gaming"))
                .Select(e => e.ActionType)
                .ToList();

            if (symbols.Count < 6)
                return;

            var predictor = new NGramPredictor(2);
            predictor.Train(symbols);
            var prediction = predictor.Predict(symbols.TakeLast(8).ToList());
            if (prediction is null || prediction.Probability < 0.5)
                return;

            _lastPredictionAt = now;
            var label = ActionLabel(prediction.Next);
            var last = events.LastOrDefault(e => e.ActionType == prediction.Next);
            var action = last is null ? null : new ButlerAction(last.ActionType, last.Payload);
            if (action?.Type == "close_app" && IsSuppressedClosePayload(action.Payload))
                return;
            var detail = PredictionTargetDetail(action);

            LastPrediction = $"{label}{detail}（{prediction.Probability:P0}）";

            var risk = action is null
                ? RiskLevel.Medium
                : SystemActionPlanner.Plan(action).Risk;

            RaiseSuggestion(new ButlerSuggestion(
                ButlerSuggestionKind.Prediction,
                $"猜你想{label}{detail}",
                $"根据你最近的操作，有 {prediction.Probability:P0} 的概率下一步是这个。",
                action,
                prediction.Probability,
                risk));
        }
        catch (Exception ex)
        {
            _log.Warn($"预测失败：{ex.Message}");
        }
    }

    private void MineCandidate(IReadOnlyList<BehaviorEvent> events, DateTimeOffset now)
    {
        _lastMineAt = now;
        try
        {
            var learnableEvents = events
                .Where(e => !ProcessSafety.IsButlerProcess(e.ForegroundApp)
                            && !ProcessSafety.IsVpnProcess(e.ForegroundApp))
                .ToList();
            var candidates = new BehaviorMiner(minEvents: 6, minConfidence: 0.7, minDays: 2)
                .Mine(learnableEvents);
            var existing = _catalog.States
                .Select(s => s.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var candidate = candidates
                .Where(c => c.Confidence >= 0.6
                            && c.TopAction is not ("foreground" or "idle" or "gaming")
                            && !existing.Contains(c.Name)
                            && !Settings.SuggestedCandidateNames.Contains(c.Name, StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Confidence)
                .FirstOrDefault();

            if (candidate is null)
                return;

            lock (_settingsGate)
            {
                Settings.SuggestedCandidateNames.Add(candidate.Name);
                SaveSettings();
            }

            RaiseSuggestion(new ButlerSuggestion(
                ButlerSuggestionKind.AddState,
                $"发现新状态：「{candidate.Name}」",
                $"{candidate.DayKind} {candidate.TimeSlot} 经常使用 {candidate.ForegroundApp}，"
                + $"高频动作 {ActionLabel(candidate.TopAction)}，置信度 {candidate.Confidence:P0}。要添加吗？",
                null,
                candidate.Confidence,
                RiskLevel.Low,
                candidate.Name));
        }
        catch (Exception ex)
        {
            _log.Warn($"挖掘候选状态失败：{ex.Message}");
        }
    }

    /// <summary>当前窗口是否确实在学习内容上（标题里要有学科关键词，而不是只有站点名/娱乐内容）。</summary>
    private static bool IsStudyRelevant(ForegroundCategory category, string? title)
    {
        if (category is ForegroundCategory.CodeEditor or ForegroundCategory.AlgorithmPractice)
            return true;

        // 浏览器/视频：标题要能看出学科（C++、MySQL、网络、socket 等），
        // 或者明显是课程/教程类标题，否则视为刷视频/开小差，不出题。
        if (category is ForegroundCategory.Browser or ForegroundCategory.VideoLearning)
            return QuizKnowledgeService.HasKnownTopic(title) || LooksLikeCourseTitle(title);

        return false;
    }

    private static readonly string[] CourseMarkers =
    {
        "教程", "教学", "讲解", "入门", "实战", "课程", "网课", "第讲", "第一讲", "第二讲",
        "公开课", "训练营", "从零", "精讲", "手写", "源码解析"
    };

    private static bool LooksLikeCourseTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title)
        && (CourseMarkers.Any(m => title.Contains(m, StringComparison.OrdinalIgnoreCase))
            || (title.Contains('第') && title.Contains('讲')));

    private string StudyContentLabel(string? title)
    {
        if (_studyClassification is { IsStudy: true } cls
            && string.Equals(title, _studyClassificationTitle, StringComparison.Ordinal))
        {
            var modelLabel = string.IsNullOrWhiteSpace(cls.Summary) ? cls.Topic : cls.Summary;
            if (!string.IsNullOrWhiteSpace(modelLabel))
                return modelLabel.Length <= 40 ? modelLabel : modelLabel[..40] + "…";
        }

        var clean = string.Empty;
        if (!string.IsNullOrWhiteSpace(title))
        {
            clean = Regex.Replace(
                title,
                @"\s*[-–—_]\s*(Google Chrome|Microsoft Edge|Mozilla Firefox|Brave|Opera|Vivaldi)\s*$",
                string.Empty,
                RegexOptions.IgnoreCase).Trim();
        }

        var label = QuizKnowledgeService.HasKnownTopic(clean)
            ? clean
            : (!string.IsNullOrWhiteSpace(Settings.StudyTopic) ? Settings.StudyTopic : clean);

        if (string.IsNullOrWhiteSpace(label))
            label = "刚才的内容";

        return label.Length <= 40 ? label : label[..40] + "…";
    }

    /// <summary>到点先悄悄把题准备好，准备好了才弹卡片；用户点确认时瞬间显示。</summary>
    private void MarkQuizResolved()
    {
        _lastQuizResolvedAt = DateTimeOffset.Now;
        _learning.ResetVideoDwell(DateTimeOffset.Now);
    }

    private async Task PrepareAutoQuizAsync(DateTimeOffset now, string title, bool force)
    {
        if (_preparingQuiz || _pendingQuiz is not null)
            return;

        if (_preparedQuiz is not null)
        {
            if (now - _preparedAt < TimeSpan.FromMinutes(30))
                return;
            _preparedQuiz = null;
            _preparedKnowledgeQuestion = null;
            _preparedSource = null;
        }

        if (!force && now - _lastAutoQuizAt < TimeSpan.FromMinutes(Settings.AutoQuizMinutes))
            return;
        if (Settings.AutoQuizMinutes <= 0)
            return;

        _preparingQuiz = true;
        try
        {
            var context = QuizContext(title);
            var known = await _quizKnowledge.PickForContextAsync(context, CancellationToken.None);
            Quiz? quiz = known is null ? null : ToQuiz(known);
            var source = "本地题库";

            if (quiz is null)
            {
                // 题库没有就现场生成；生成不出来就不弹卡片，避免"点了却没有题"。
                if (!QuizKnowledgeService.HasKnownTopic(context))
                    return;

                quiz = await _learning.GenerateQuizAsync(QuizPromptContext(title), CancellationToken.None);
                if (quiz is null)
                    return;

                source = _learning.LastQuizSource == "strong"
                    ? "DeepSeek 生成"
                    : $"{ModelLabel()} 生成";
            }

            _preparedQuiz = quiz;
            _preparedKnowledgeQuestion = known;
            _preparedSource = source;
            _preparedAt = now;
            _quizCardAt = now;
            MarkQuizResolved();

            var content = StudyContentLabel(title);
            var minutes = Math.Max(1, Settings.AutoQuizMinutes);
            var cardTitle = force
                ? $"看了一会儿「{content}」，来道题练练？"
                : $"你已经看「{content}」{minutes} 分钟了，要不要来道题练习一下？";
            var cardDescription =
                $"点一下我会按「{content}」出一道选择题，巩固刚才学的内容。";

            RaiseSuggestion(new ButlerSuggestion(
                ButlerSuggestionKind.LearningQuiz,
                cardTitle,
                cardDescription,
                null,
                0.7,
                RiskLevel.Low,
                title));
        }
        catch (Exception ex)
        {
            _log.Warn($"预生成题目失败：{ex.Message}");
        }
        finally
        {
            _preparingQuiz = false;
        }
    }

    private void HandleLearningEvent(LearningEvent learningEvent)
    {
        switch (learningEvent.Kind)
        {
            case LearningEventKind.Stuck:
                RaiseSuggestion(new ButlerSuggestion(
                    ButlerSuggestionKind.LearningHint,
                    "卡住了？要一个提示吗",
                    $"你在「{Trim(learningEvent.WindowTitle)}」上已经有一会儿没操作了。",
                    null,
                    0.7,
                    RiskLevel.Low,
                    learningEvent.WindowTitle));
                break;

            case LearningEventKind.VideoFinished:
                // 刚出过题/刚答完题的一段时间内不再因“离开视频窗口”马上推题。
                if (DateTimeOffset.Now - _lastQuizResolvedAt
                    < TimeSpan.FromMinutes(Math.Max(1, Settings.AutoQuizMinutes)))
                    break;

                // 看完视频先把题准备好，但只有内容与学习相关才出题。
                if (IsStudyRelevant(ForegroundCategory.VideoLearning, learningEvent.WindowTitle))
                {
                    _learning.ResetVideoDwell(DateTimeOffset.Now);
                    _ = PrepareAutoQuizAsync(DateTimeOffset.Now, learningEvent.WindowTitle, force: true);
                }

                break;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;
    private Thread? _mediaAwakeThread;
    private volatile bool _mediaWatching;
    private DateTimeOffset _lastMediaSeenAt = DateTimeOffset.MinValue;

    private bool IsIdleWakeState() =>
        CurrentState.Id is "work" or "game" or "study" or "server";

    /// <summary>看视频/处于工作、游戏、学习状态时阻止 Windows 关屏/睡眠。</summary>
    private void UpdateMediaAwake()
    {
        try
        {
            var watching = IsWatchingMedia() || IsIdleWakeState();
            if (!watching)
            {
                _mediaWatching = false;
                return;
            }

            _lastMediaSeenAt = DateTimeOffset.Now;

            if (_mediaAwakeThread is { IsAlive: true })
            {
                _mediaWatching = true;
                return;
            }

            _mediaWatching = true;
            _mediaAwakeThread = new Thread(MediaAwakeLoop)
            {
                IsBackground = true,
                Name = "ButlerMediaAwake"
            };
            _mediaAwakeThread.Start();
            _log.Info(IsIdleWakeState()
                ? $"当前处于「{CurrentState.Name}」状态，已阻止 Windows 关屏/睡眠。"
                : "检测到正在播放视频/媒体，已阻止 Windows 关屏/睡眠。");
        }
        catch
        {
            // 阻止休眠失败不影响主流程。
        }
    }

    private void MediaAwakeLoop()
    {
        try
        {
            while (_mediaWatching && !_stopping)
            {
                SetThreadExecutionState(EsContinuous | EsDisplayRequired | EsSystemRequired);
                Thread.Sleep(TimeSpan.FromSeconds(20));
            }
        }
        finally
        {
            SetThreadExecutionState(EsContinuous);
            _log.Info("视频/媒体已停止，恢复 Windows 正常空闲策略。");
        }
    }

    private void ReleaseMediaAwake()
    {
        _mediaWatching = false;
        _mediaAwakeThread = null;
    }

    private bool IsWatchingMedia()
    {
        try
        {
            var foreground = _foregroundSource.GetForeground();
            var process = ForegroundAppClassifier.Normalize(foreground.ProcessName);
            var mediaApps = new[]
            {
                "vlc", "mpv", "potplayermini64", "bilibili", "cloudmusic", "qqmusic",
                "spotify", "wmplayer", "mpc-hc64", "mpc-be64"
            };
            if (mediaApps.Contains(process))
                return true;

            if (!VpnAutoPolicy.IsBrowserProcess(foreground.ProcessName))
                return false;

            var title = foreground.WindowTitle ?? string.Empty;
            var videoWords = new[]
            {
                "bilibili", "哔哩哔哩", "youtube", "视频", "直播", "播放", "电影",
                "剧集", "番剧", "网课", "课程", "教程", "mv", "短片"
            };
            return videoWords.Any(w => title.Contains(w, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private void OnIdleEntered(TimeSpan idle)
    {
        // 启动或从睡眠唤醒时，Windows 仍会报告“上次输入是很久以前”：
        // 这不是用户真的离开，不能一开机就关屏/休眠。
        if (DateTimeOffset.Now - _awakeSince < TimeSpan.FromMinutes(2))
        {
            _log.Info($"检测到启动/唤醒时的历史空闲（{idle.TotalMinutes:F0} 分钟），忽略本次空闲动作。");
            return;
        }

        _lastIdleDuration = idle;
        _previousPowerPlan = _powerPlans.GetActiveGuid();

        var now = DateTimeOffset.Now;
        // 空闲时间不应算进前台程序的停留时长，段结束点回退到最后一次输入。
        var segment = _segments.Flush(now - idle);
        if (segment is not null)
            AppendForeground(segment);
        _segments.Reset();

        _services.Store.Append(new BehaviorEvent(
            now, CurrentState.Id, "idle", string.Empty, null, (long)idle.TotalMilliseconds));

        // 看视频/直播时没有键鼠输入，但人是在的：不要关屏、不要休眠。
        // 工作/游戏/学习状态下也一律不自动休眠（用户要求）。
        // 5 分钟内检测到过媒体也算（避免取前台瞬间误判导致黑屏）。
        if (IsIdleWakeState())
        {
            _log.Info($"已空闲 {idle.TotalMinutes:F0} 分钟，当前处于「{CurrentState.Name}」状态，不自动休眠。");
            return;
        }

        if (IsWatchingMedia()
            || DateTimeOffset.Now - _lastMediaSeenAt < TimeSpan.FromMinutes(5))
        {
            _log.Info($"已空闲 {idle.TotalMinutes:F0} 分钟，但检测到正在/刚播放过视频，跳过省电/休眠。");
            return;
        }

        switch (Settings.IdleBehavior)
        {
            case IdleBehavior.PowerSaver:
                _powerPlans.SetGuid(PowerPlans.PowerSaverGuid);
                AddChat("系统", $"已空闲 {idle.TotalMinutes:F0} 分钟，切换到省电模式。");
                break;

            case IdleBehavior.PowerSaverAndMonitorOff:
                _powerPlans.SetGuid(PowerPlans.PowerSaverGuid);
                WindowsSystemAdapter.TurnOffMonitor();
                AddChat("系统", $"已空闲 {idle.TotalMinutes:F0} 分钟，切换到省电模式并关闭屏幕。");
                break;

            case IdleBehavior.Sleep:
                AddChat("系统", $"已空闲 {idle.TotalMinutes:F0} 分钟，准备进入睡眠（如不需要可在设置里改空闲行为）。");
                _adapter.TryExecute(new ButlerAction("shutdown", "sleep"), out _);
                break;
        }

        _log.Info($"用户空闲 {idle.TotalMinutes:F0} 分钟，已降低能耗。");
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            _awakeSince = DateTimeOffset.Now;
            _log.Info("系统从睡眠/休眠恢复，重置空闲判断。");
        }
    }

    private void OnResumed(TimeSpan idle)
    {
        if (_previousPowerPlan is not null)
            _powerPlans.SetGuid(_previousPowerPlan);

        _segments.Reset();
        _log.Info($"用户恢复活动（空闲约 {idle.TotalMinutes:F0} 分钟）。");
    }

    /// <summary>用户点“不再提醒”：持久化，重启后也不再弹同一条建议。</summary>
    public void DismissSuggestion(ButlerSuggestion suggestion)
    {
        // 出题相关卡片只是本次收起，不写入“以后不再提醒”，否则以后永远不出题了。
        if (suggestion.Kind == ButlerSuggestionKind.LearningQuiz)
        {
            _preparedQuiz = null;
            _preparedKnowledgeQuestion = null;
            _preparedSource = null;
            _quizCardAt = DateTimeOffset.MinValue;
            _lastAutoQuizAt = DateTimeOffset.Now;
            return;
        }

        if (suggestion.Kind == ButlerSuggestionKind.QuizExplain)
        {
            _explainAsked = true;
            return;
        }

        var key = SuggestionKey(suggestion);
        lock (_settingsGate)
        {
            Settings.DismissedSuggestionKeys ??= new List<string>();
            if (!Settings.DismissedSuggestionKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                Settings.DismissedSuggestionKeys.Add(key);
                SaveSettings();
            }
        }

        _log.Info($"用户不再提醒建议：{key}");
        AddChat("系统", $"已忽略「{suggestion.Title}」，以后不再提醒。");
    }

    private bool IsDismissed(ButlerSuggestion suggestion)
    {
        var key = SuggestionKey(suggestion);
        lock (_settingsGate)
        {
            return Settings.DismissedSuggestionKeys is not null
                   && Settings.DismissedSuggestionKeys.Contains(key, StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string SuggestionKey(ButlerSuggestion suggestion) =>
        string.IsNullOrWhiteSpace(suggestion.Key) ? suggestion.Title : suggestion.Key;

    private bool IsSuppressedClose(ButlerSuggestion suggestion) =>
        suggestion.Action?.Type == "close_app" && IsSuppressedClosePayload(suggestion.Action.Payload);

    private bool IsSuppressedClosePayload(string? payload)
    {
        var name = ForegroundAppClassifier.Normalize(payload);
        if (string.IsNullOrWhiteSpace(name))
            return false;

        lock (_settingsGate)
        {
            return Settings.SuppressedCloseApps is not null
                   && Settings.SuppressedCloseApps.Contains(name, StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SuppressCloseApp(string payload)
    {
        var name = ForegroundAppClassifier.Normalize(payload);
        if (string.IsNullOrWhiteSpace(name))
            return;

        var added = false;
        lock (_settingsGate)
        {
            Settings.SuppressedCloseApps ??= new List<string>();
            if (!Settings.SuppressedCloseApps.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                Settings.SuppressedCloseApps.Add(name);
                SaveSettings();
                added = true;
            }
        }

        if (added)
            AddChat("系统", $"「{name}」已经关过一次（有些服务会自动重启），以后不再建议关闭它。");
    }

    private bool IsLearningWarmup(DateTimeOffset now, IReadOnlyList<BehaviorEvent>? events = null)
    {
        var hours = Math.Max(0, Settings.LearningWarmupHours);
        if (hours == 0)
            return false;

        events ??= _services.Store.GetAll();
        if (events.Count == 0)
            return true;

        return now - events.Min(e => e.Timestamp) < TimeSpan.FromHours(hours);
    }

    private void RaiseSuggestion(ButlerSuggestion suggestion)
    {
        if (IsLearningWarmup(DateTimeOffset.Now) || IsDismissed(suggestion) || IsSuppressedClose(suggestion))
            return;

        var now = DateTimeOffset.Now;
        if (suggestion.Title == _lastSuggestionTitle
            && now - _lastSuggestionAt < TimeSpan.FromMinutes(2))
            return;

        // 建议关闭进程前先附上“这个进程是谁”的说明，避免关掉系统/软件的正常后台组件。
        if (suggestion.Action?.Type == "close_app"
            && !string.IsNullOrWhiteSpace(suggestion.Action.Payload)
            && !suggestion.Description.Contains("进程说明", StringComparison.Ordinal))
        {
            var info = ProcessDescriber.Describe(suggestion.Action.Payload);
            suggestion = suggestion with
            {
                Description = suggestion.Description + "\n\n" + info
            };
        }

        _lastSuggestionTitle = suggestion.Title;
        _lastSuggestionAt = now;
        SuggestionRaised?.Invoke(suggestion);
    }

    private static bool LooksLikeQuestion(string text) =>
        text.Contains('？') || text.Contains('?')
        || new[]
        {
            "哪些", "什么", "怎么", "为什么", "为何", "多少", "几点", "介绍",
            "如何", "是谁", "哪一", "有哪些", "能不能", "可以吗", "是什么"
        }.Any(word => text.Contains(word, StringComparison.Ordinal));

    private static bool IsGreeting(string text)
    {
        var trimmed = text.Trim();
        return trimmed is "你好" or "您好" or "hi" or "hello" or "hey" or "在吗"
               || trimmed.StartsWith("你好", StringComparison.Ordinal)
               || trimmed.StartsWith("您好", StringComparison.Ordinal);
    }

    private static bool IsClarification(string text) =>
        new[] { "没听懂", "听不懂", "没明白", "不明白", "没懂", "解释一下", "简单点", "重说" }
            .Any(word => text.Contains(word, StringComparison.Ordinal));

    private static bool IsSelfIntroQuestion(string text) =>
        new[] { "你是谁", "你是什么", "你能干", "你能做", "你会什么", "介绍一下你", "怎么用", "有什么功能" }
            .Any(word => text.Contains(word, StringComparison.Ordinal))
        || text.Trim().Equals("帮助", StringComparison.Ordinal);

    private ChatReply OpenCommand(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return RuleReply("要打开什么？");

        var url = KnownUrl(target);
        if (url is null && Uri.TryCreate(target, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            url = target;

        var action = url is not null
            ? new ButlerAction("open_url", url)
            : new ButlerAction("launch_app", target);

        return new ChatReply(
            $"好的，要我现在打开「{target}」吗？\n\n（来源：Butler 规则）",
            new ButlerSuggestion(
                ButlerSuggestionKind.Proactive,
                $"打开「{target}」",
                url ?? $"启动程序 {target}",
                action,
                0.9,
                RiskLevel.Low));
    }

    private static ChatReply ConfirmAction(string name, ButlerAction action) =>
        new($"「{name}」属于高风险操作，我不会自动执行。确认后才会动手。\n\n（来源：Butler 规则）",
            new ButlerSuggestion(
                ButlerSuggestionKind.Proactive,
                name,
                "高风险动作，需要二次确认。",
                action,
                0.9,
                RiskLevel.High));

    private async Task<string?> TryChatAsync(string input, CancellationToken ct)
    {
        const string system =
            "你是桌面管家 Butler，说话简短、务实、中文。只输出 JSON：{\"reply\":\"...\"}。" +
            "不要声称已经执行了任何动作，只能建议。";
        var user =
            $"当前状态：{CurrentState.Name}；前台程序：{_lastForeground}；" +
            $"用户说：{input}";

        try
        {
            var content = await _services.Llm.CompleteAsync(system, user, ct);
            if (string.IsNullOrWhiteSpace(content))
                return null;

            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("reply", out var reply)
                && reply.GetString() is { Length: > 0 } text)
                return text.Trim();
        }
        catch (Exception ex)
        {
            _log.Warn($"对话生成失败：{ex.Message}");
        }

        return null;
    }

    private string QuizPromptContext(string? title)
    {
        var clean = string.Empty;
        if (!string.IsNullOrWhiteSpace(title))
        {
            clean = Regex.Replace(
                title,
                @"\s*[-–—_]\s*(Google Chrome|Microsoft Edge|Mozilla Firefox|Brave|Opera|Vivaldi)\s*$",
                string.Empty,
                RegexOptions.IgnoreCase).Trim();
        }

        // 标题能看出学科时以标题为准（例如正在看 Linux 课）；
        // 「学习主题」只在标题看不出主题时兜底，不能反过来把 C++ 主题套到 Linux 视频上。
        if (QuizKnowledgeService.HasKnownTopic(clean))
            return clean;

        if (!string.IsNullOrWhiteSpace(Settings.StudyTopic))
            return string.IsNullOrWhiteSpace(clean)
                ? Settings.StudyTopic
                : $"{clean}；学习主题：{Settings.StudyTopic}";

        return clean;
    }

    private string QuizContext(string? title)
    {
        if (_studyClassification is { IsStudy: true } cls
            && string.Equals(title, _studyClassificationTitle, StringComparison.Ordinal))
        {
            var extra = string.Join(" ", new[] { cls.Topic, cls.Summary }
                .Concat(cls.Keywords)
                .Where(x => !string.IsNullOrWhiteSpace(x)));
            if (!string.IsNullOrWhiteSpace(extra))
                return $"{title} {extra}".Trim();
        }

        if (QuizKnowledgeService.HasKnownTopic(title))
            return title!;

        if (!string.IsNullOrWhiteSpace(Settings.StudyTopic))
            return Settings.StudyTopic;

        return title ?? string.Empty;
    }

    public Quiz? PendingQuiz => _pendingQuiz;

    /// <summary>界面点选项作答（替代输入 1/2/3/4）。</summary>
    public void AnswerPendingQuiz(int index)
    {
        var quiz = _pendingQuiz;
        if (quiz is null)
        {
            AddChat("Butler", "现在没有待答的题。\n\n（来源：Butler 规则）");
            return;
        }

        if (index < 0 || index >= quiz.Options.Count)
            return;

        var knowledge = _pendingKnowledgeQuestion;
        _pendingQuiz = null;
        _pendingKnowledgeQuestion = null;
        _explainAsked = false;
        _lastAutoQuizAt = DateTimeOffset.Now;
        MarkQuizResolved();

        if (knowledge is not null)
            _quizKnowledge.RecordResult(knowledge, index == quiz.AnswerIndex);

        AddChat("Butler", GradeQuiz(quiz, index).Text);
    }

    private static Quiz ToQuiz(KnowledgeQuestion question) =>
        new(question.Question, question.Options, question.AnswerIndex, question.Explanation);

    private static string WithSource(string text, string source) =>
        text + $"\n\n（来源：{source}）";

    private ChatReply RuleReply(string text) => new(WithSource(text, "Butler 规则"));

    private string ModelLabel()
    {
        if (_localModel.StatusText.Contains("就绪", StringComparison.Ordinal))
            return "本地模型 qwen2.5:3b";

        var deepSeekReady = !string.IsNullOrWhiteSpace(Settings.DeepSeekApiKey)
                            || !string.IsNullOrWhiteSpace(
                                Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY"));
        return deepSeekReady ? "DeepSeek" : "规则（未接入模型）";
    }

    private static string FormatQuiz(Quiz quiz)
    {
        if (!quiz.IsMultipleChoice)
            return quiz.Question;

        var lines = new List<string> { quiz.Question };
        for (var i = 0; i < quiz.Options.Count; i++)
            lines.Add($"{i + 1}. {quiz.Options[i]}");

        // 解析留到判分后再说，避免提前剧透答案。
        return string.Join(Environment.NewLine, lines);
    }

    private static int? ParseChoice(string text, int optionCount)
    {
        var t = text.Trim().TrimEnd('.', '、', ')', '）', '。');
        if (int.TryParse(t, out var number) && number >= 1 && number <= optionCount)
            return number - 1;

        if (t.Length == 1 && char.IsLetter(t[0]))
        {
            var letter = char.ToUpperInvariant(t[0]);
            if (letter >= 'A' && letter < 'A' + optionCount)
                return letter - 'A';
        }

        return null;
    }

    private ChatReply GradeQuiz(Quiz quiz, int? choice)
    {
        if (quiz.IsMultipleChoice && choice is not null)
        {
            var correct = quiz.AnswerIndex!.Value;
            var correctText = quiz.Options[correct];
            var explanation = string.IsNullOrWhiteSpace(quiz.Explanation)
                ? string.Empty
                : $"\n\n解析：{quiz.Explanation}";

            var verdict = choice.Value == correct
                ? $"答对了 ✅ 正确答案是 {correct + 1}. {correctText}"
                : $"答错了 ❌ 正确答案是 {correct + 1}. {correctText}";
            return new ChatReply(WithSource(verdict + explanation, "Butler 规则判分（未调用模型）"));
        }

        var hint = string.IsNullOrWhiteSpace(quiz.Explanation)
            ? string.Empty
            : $"\n\n自查点：{quiz.Explanation}";
        return new ChatReply(WithSource($"收到你的答案。{hint}", "Butler 规则（未调用模型）"));
    }

    private static bool IsCommandText(string text) =>
        new[]
        {
            "换节点", "网络不好", "网络卡", "开vpn", "关vpn", "打开", "关机", "重启", "锁屏",
            "清理", "缓存", "节点", "vpn", "clash", "你是谁", "你能干", "没听懂", "安装",
            "出题", "题库", "随机出题", "来道题", "面经"
        }.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static string ActionLabel(string action) => action switch
    {
        "open_url" => "打开网页",
        "launch_app" => "启动程序",
        "close_app" => "关闭程序",
        "run_script" => "执行脚本",
        "set_system" => "调整系统设置",
        "clean_cache" => "清理缓存",
        "shutdown" => "关机/重启",
        "foreground" => "使用程序",
        _ => action
    };

    private static string PredictionTargetDetail(ButlerAction? action)
    {
        if (action is null || string.IsNullOrWhiteSpace(action.Payload))
            return string.Empty;

        return action.Type switch
        {
            "close_app" or "launch_app" or "open_url" => $"：{Trim(action.Payload)}",
            _ => string.Empty
        };
    }

    private static string? KnownUrl(string target)
    {
        var text = target.Trim().ToLowerInvariant().Replace(" ", string.Empty);
        if (text is "b站" or "bilibili" or "哔哩哔哩")
            return "https://www.bilibili.com";
        if (text is "youtube" or "油管")
            return "https://www.youtube.com";
        if (text is "leetcode" or "力扣")
            return "https://leetcode.cn";
        if (text is "github")
            return "https://github.com";
        if (text is "百度" or "baidu")
            return "https://www.baidu.com";
        return null;
    }

    private static string Trim(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "当前窗口";
        return text.Length <= 30 ? text : text[..30] + "…";
    }

    private void AddChat(string speaker, string text)
    {
        _log.Info($"[chat] {speaker}: {text}");
        ChatMessageAdded?.Invoke(new ChatMessage(DateTimeOffset.Now, false, text));
    }
}
