using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Butler.Core.Models;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;
using Butler.Windows.Services;

namespace Butler.Windows.ViewModels;

public sealed class QuizChoiceItem
{
    public QuizChoiceItem(int index, string text)
    {
        Index = index;
        Text = text;
    }

    public int Index { get; }
    public string Text { get; }
}

public sealed class ChatMessageItem
{
    public ChatMessageItem(string text, bool isUser, DateTimeOffset at)
    {
        Text = text;
        IsUser = isUser;
        TimeText = at.ToString("HH:mm");
    }

    public string Text { get; }
    public bool IsUser { get; }
    public string TimeText { get; }
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly ButlerRuntime _runtime;
    private readonly AppSettings _settings;
    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    private readonly IAppLog? _log;

    private ButlerSuggestion? _pendingSuggestion;
    private StateDefinition? _selectedState;
    private bool _isSettingsOpen;
    private bool _isStatePickerOpen;
    private bool _isBusy;
    private string _inputText = string.Empty;
    private SystemSnapshot? _snapshot;

    public MainViewModel(ButlerRuntime runtime, AppSettings settings, IAppLog? log = null)
    {
        _runtime = runtime;
        _settings = settings;
        _log = log;
        _dispatcher = System.Windows.Application.Current.Dispatcher;

        ChatMessages = new ObservableCollection<ChatMessageItem>();
        States = new ObservableCollection<StateDefinition>(runtime.States);
        _selectedState = States.FirstOrDefault(s => s.Id == runtime.CurrentState.Id);

        _runtime.ChatMessageAdded += OnChatMessage;
        _runtime.SnapshotUpdated += OnSnapshot;
        _runtime.StateChanged += OnStateChanged;
        _runtime.SuggestionRaised += OnSuggestion;
        _runtime.SuggestionExpired += () => Post(() =>
        {
            if (_pendingSuggestion?.Kind is ButlerSuggestionKind.LearningQuiz or ButlerSuggestionKind.QuizExplain)
                ClearSuggestion();
        });
        _runtime.VpnStatusUpdated += _ => Raise(nameof(VpnText));
        _runtime.LocalModelStatusChanged += () => _dispatcher.Invoke(() =>
        {
            Raise(nameof(AiStatusText));
            Raise(nameof(AiPulling));
            Raise(nameof(AiPullPercent));
        });
        _runtime.StatePickerRequested += () => Post(() => IsStatePickerOpen = true);

        AddMessage("Butler", "你好，我是 Butler。默认只读，只给建议；在设置里可以调整权限。");
        RefreshAll();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ChatMessageItem> ChatMessages { get; }
    public ObservableCollection<StateDefinition> States { get; }

    public string[] PermissionOptions { get; } =
    {
        "只读（只建议）",
        "半自动（达到阈值才执行）",
        "全自动（允许 AI 改序列）"
    };

    public StateDefinition? SelectedState
    {
        get => _selectedState;
        set { _selectedState = value; Raise(); }
    }

    public string InputText
    {
        get => _inputText;
        set { _inputText = value; Raise(); }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set { _isBusy = value; Raise(); }
    }

    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set { _isSettingsOpen = value; Raise(); }
    }

    public bool AutoMinimizeUi
    {
        get => _settings.UiAutoMinimizeMinutes > 0;
        set
        {
            var minutes = value ? 3 : 0;
            if (_settings.UiAutoMinimizeMinutes == minutes)
                return;
            _settings.UiAutoMinimizeMinutes = minutes;
            Save();
            Raise();
        }
    }

    public bool ClashVergeAutoSetup
    {
        get => _settings.ClashVergeAutoSetup;
        set
        {
            if (_settings.ClashVergeAutoSetup == value)
                return;
            _settings.ClashVergeAutoSetup = value;
            Save();
            Raise();
        }
    }

    public bool AutoSetupLocalModel
    {
        get => _settings.AutoSetupLocalModel;
        set
        {
            if (_settings.AutoSetupLocalModel == value)
                return;
            _settings.AutoSetupLocalModel = value;
            Save();
            Raise();
        }
    }

    public bool AutoQuiz
    {
        get => _settings.AutoQuizMinutes > 0;
        set
        {
            var minutes = value ? 15 : 0;
            if (_settings.AutoQuizMinutes == minutes)
                return;
            _settings.AutoQuizMinutes = minutes;
            Save();
            Raise();
        }
    }

    public string DeepSeekApiKey
    {
        get => _settings.DeepSeekApiKey;
        set
        {
            var v = value ?? string.Empty;
            if (_settings.DeepSeekApiKey == v)
                return;
            _settings.DeepSeekApiKey = v;
            Save();
            Raise();
            DeepSeekKeyStatus = string.Empty;
        }
    }

    private string _deepSeekKeyStatus = string.Empty;

    public string DeepSeekKeyStatus
    {
        get => _deepSeekKeyStatus;
        private set
        {
            if (_deepSeekKeyStatus == value)
                return;
            _deepSeekKeyStatus = value;
            Raise(nameof(DeepSeekKeyStatus));
        }
    }

    public async Task SaveAndTestDeepSeekAsync()
    {
        var key = (_settings.DeepSeekApiKey ?? string.Empty).Trim();
        if (key.Length == 0)
        {
            DeepSeekKeyStatus = "还没填 Key；也可以用环境变量 DEEPSEEK_API_KEY。";
            return;
        }

        _settings.DeepSeekApiKey = key;
        Save();
        DeepSeekKeyStatus = "已保存，正在测试连接…";

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var payload = JsonSerializer.Serialize(new
            {
                model = "deepseek-chat",
                messages = new[] { new { role = "user", content = "回复OK" } },
                max_tokens = 5
            });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(
                "https://api.deepseek.com/chat/completions", content);
            var text = await response.Content.ReadAsStringAsync();

            DeepSeekKeyStatus = response.IsSuccessStatusCode
                ? "已保存；连接成功 ✅ DeepSeek 可用（本地模型不可用时会自动用它）"
                : $"已保存；连接失败 HTTP {(int)response.StatusCode}：{TrimStatus(text)}";
        }
        catch (Exception ex)
        {
            DeepSeekKeyStatus = $"已保存；连接失败：{ex.Message}";
        }
    }

    private static string TrimStatus(string text) =>
        text.Length <= 120 ? text : text[..120] + "…";

    public string AiStatusText => _runtime.LocalModelStatus;

    public bool AiPulling => _runtime.LocalModelPulling;

    public int AiPullPercent => _runtime.LocalModelPullPercent;

    public async Task SetupLocalModelAsync() => await _runtime.SetupLocalModelAsync();

    public AppSettings Settings => _settings;

    public bool IsStatePickerOpen
    {
        get => _isStatePickerOpen;
        set { _isStatePickerOpen = value; Raise(); }
    }

    public string CurrentStateName => _runtime.CurrentState.Name;
    public string CurrentStateDescription => _runtime.CurrentState.Description;
    public string ForegroundText => string.IsNullOrWhiteSpace(_runtime.ForegroundApp)
        ? "正在等待采集前台程序…"
        : $"正在使用：{_runtime.ForegroundApp} · {Trim(_runtime.ForegroundTitle)}";

    public string PredictionText => $"猜你想：{_runtime.LastPrediction}";
    public string VpnText => _runtime.VpnStatus.Message;
    public string ApiText => string.IsNullOrWhiteSpace(_runtime.ApiUrl)
        ? "本地服务未启动"
        : "本地服务 " + _runtime.ApiUrl.Replace("http://", string.Empty, StringComparison.Ordinal);
    public string FooterStatus => _runtime.IsGaming ? "游戏模式" : ModeText;

    public string ModeText => _settings.Permission switch
    {
        AiPermissionMode.ReadOnly => "只读",
        AiPermissionMode.SemiAuto => "半自动",
        _ => "全自动"
    };

    public string DataPathText => _runtime.ApiUrl.Length > 0
        ? $"API：{_runtime.ApiUrl}　设置：%APPDATA%\\Butler\\settings.json"
        : "设置：%APPDATA%\\Butler\\settings.json";

    public bool IsTopmost
    {
        get => _settings.AlwaysOnTop;
        set
        {
            if (_settings.AlwaysOnTop == value)
                return;
            _settings.AlwaysOnTop = value;
            Save();
            Raise();
            Raise(nameof(PinIconText));
            Raise(nameof(PinTooltip));
        }
    }

    public string PinIconText => _settings.AlwaysOnTop ? "◉" : "◎";

    public string PinTooltip => _settings.AlwaysOnTop ? "已置顶，点一下取消置顶" : "窗口置顶";

    public bool IsAutoStart
    {
        get => _settings.AutoStart;
        set
        {
            if (_settings.AutoStart == value)
                return;

            if (_runtime.SetAutostart(value))
            {
                _settings.AutoStart = value;
                Raise();
            }
            else
            {
                Raise();
            }
        }
    }

    public bool AllowAutoClose
    {
        get => _settings.AllowAutoCloseBackgroundApps;
        set
        {
            if (_settings.AllowAutoCloseBackgroundApps == value)
                return;
            _settings.AllowAutoCloseBackgroundApps = value;
            Save();
            Raise();
        }
    }

    public int PermissionIndex
    {
        get => (int)_settings.Permission;
        set
        {
            if (!Enum.IsDefined(typeof(AiPermissionMode), value))
                return;
            SetPermission((AiPermissionMode)value);
        }
    }

    public bool IsReadOnly => _settings.Permission == AiPermissionMode.ReadOnly;
    public bool IsSemiAuto => _settings.Permission == AiPermissionMode.SemiAuto;
    public bool IsFullAuto => _settings.Permission == AiPermissionMode.FullAuto;

    public void SetPermission(AiPermissionMode mode)
    {
        if (_settings.Permission == mode)
            return;

        _settings.Permission = mode;
        Save();
        Raise(nameof(IsReadOnly));
        Raise(nameof(IsSemiAuto));
        Raise(nameof(IsFullAuto));
        Raise(nameof(PermissionIndex));
        Raise(nameof(ModeText));
        Raise(nameof(FooterStatus));
    }

    public string VramText
    {
        get
        {
            if (_snapshot?.VramUsedMb is not { } used || _snapshot.VramTotalMb is not { } total)
                return "未检测到";
            return $"{used:F0} / {total:F0} MB（{_snapshot.VramPercent:F0}%）";
        }
    }

    public string RamText => _snapshot is null
        ? "—"
        : $"{_snapshot.RamUsedMb / 1024d:F1} / {_snapshot.RamTotalMb / 1024d:F1} GB（{_snapshot.RamPercent:F0}%）";

    public string CpuText => _snapshot?.CpuPercent is { } cpu
        ? $"{cpu:F0}%"
        : "—";

    public double VramPercent => _snapshot?.VramPercent ?? 0;
    public double RamPercent => _snapshot?.RamPercent ?? 0;
    public double CpuPercent => _snapshot?.CpuPercent ?? 0;

    public bool SuggestionVisible => _pendingSuggestion is not null;
    public string SuggestionTitle => _pendingSuggestion?.Title ?? string.Empty;
    public string SuggestionDescription => _pendingSuggestion?.Description ?? string.Empty;
    public string SuggestionConfidence => _pendingSuggestion is null
        ? string.Empty
        : $"置信度 {_pendingSuggestion.Confidence:P0} · {RiskText(_pendingSuggestion.Risk)}";

    public string SuggestionButtonText => _pendingSuggestion?.Kind switch
    {
        ButlerSuggestionKind.SwitchState => "切换",
        ButlerSuggestionKind.AddState => "添加",
        ButlerSuggestionKind.LearningHint => "来个提示",
        ButlerSuggestionKind.QuizExplain => "看解析",
        ButlerSuggestionKind.LearningQuiz => "出题",
        ButlerSuggestionKind.Resume => "选状态",
        _ => _pendingSuggestion?.Risk == Butler.Core.Policy.RiskLevel.High ? "确认执行" : "执行"
    };

    public async Task SendAsync()
    {
        var text = InputText.Trim();
        if (text.Length == 0 || IsBusy)
            return;

        InputText = string.Empty;
        AddMessage(IsUser: true, text, system: false);

        IsBusy = true;
        try
        {
            var reply = await _runtime.AskAsync(text);
            AddMessage("Butler", reply.Text);
            RefreshQuiz();
            if (reply.Suggestion is not null)
                ShowSuggestion(reply.Suggestion);
        }
        catch (Exception ex)
        {
            AddMessage("系统", $"出错了：{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SwitchSelectedStateAsync()
    {
        if (SelectedState is null)
            return;

        IsBusy = true;
        try
        {
            await _runtime.SwitchStateAsync(SelectedState.Id);
            RefreshStates();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExecuteSuggestionAsync()
    {
        if (_pendingSuggestion is null)
            return;

        var suggestion = _pendingSuggestion;
        var confirmed = suggestion.Risk != Butler.Core.Policy.RiskLevel.High;
        if (!confirmed)
        {
            var answer = System.Windows.MessageBox.Show(
                $"{suggestion.Title}\n\n{suggestion.Description}\n\n这是高风险动作，确定要执行吗？",
                "Butler · 二次确认",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (answer != System.Windows.MessageBoxResult.Yes)
                return;
            confirmed = true;
        }

        IsBusy = true;
        try
        {
            var ok = await _runtime.ExecuteSuggestionAsync(suggestion, confirmed);
            if (ok)
                ClearSuggestion();
            RefreshStates();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void DismissSuggestion()
    {
        if (_pendingSuggestion is null)
            return;

        _runtime.DismissSuggestion(_pendingSuggestion);
        ClearSuggestion();
    }

    private void ClearSuggestion()
    {
        _pendingSuggestion = null;
        Raise(nameof(SuggestionVisible));
        Raise(nameof(SuggestionTitle));
        Raise(nameof(SuggestionDescription));
        Raise(nameof(SuggestionConfidence));
        Raise(nameof(SuggestionButtonText));
    }

    public async Task PickStateAsync(string stateId)
    {
        IsStatePickerOpen = false;
        IsBusy = true;
        try
        {
            await _runtime.SwitchStateAsync(stateId);
            RefreshStates();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task TestVpnAsync()
    {
        IsBusy = true;
        try
        {
            var message = await _runtime.SelectFastestVpnNodeAsync();
            AddMessage("系统", message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void SaveSettings() => Save();

    public void OpenLogFolder()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Butler", "logs");
        Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir)
        {
            UseShellExecute = true
        });
    }

    private void OnChatMessage(ChatMessage message) => Post(() =>
    {
        ChatMessages.Add(new ChatMessageItem(message.Text, message.IsUser, message.At));
        TrimChat();
        RefreshQuiz();
    });

    public ObservableCollection<QuizChoiceItem> QuizChoices { get; } = new();

    public bool QuizVisible => _runtime.PendingQuiz is not null;

    public string QuizQuestion => _runtime.PendingQuiz?.Question ?? string.Empty;

    public void RefreshQuiz()
    {
        var quiz = _runtime.PendingQuiz;
        QuizChoices.Clear();
        if (quiz is not null)
        {
            for (var i = 0; i < quiz.Options.Count; i++)
                QuizChoices.Add(new QuizChoiceItem(i, $"{(char)('A' + i)}. {quiz.Options[i]}"));
        }

        Raise(nameof(QuizVisible));
        Raise(nameof(QuizQuestion));
    }

    public void AnswerQuiz(int index)
    {
        _runtime.AnswerPendingQuiz(index);
        RefreshQuiz();
    }

    private void OnSnapshot(SystemSnapshot snapshot) => Post(() =>
    {
        _snapshot = snapshot;
        Raise(nameof(VramText));
        Raise(nameof(VramPercent));
        Raise(nameof(RamText));
        Raise(nameof(RamPercent));
        Raise(nameof(CpuText));
        Raise(nameof(CpuPercent));
        Raise(nameof(ForegroundText));
        Raise(nameof(PredictionText));
    });

    private void OnStateChanged(StateDefinition state) => Post(() =>
    {
        SelectedState = States.FirstOrDefault(s => s.Id == state.Id);
        Raise(nameof(CurrentStateName));
        Raise(nameof(CurrentStateDescription));
        Raise(nameof(FooterStatus));
    });

    private void OnSuggestion(ButlerSuggestion suggestion) => Post(() => ShowSuggestion(suggestion));

    private void ShowSuggestion(ButlerSuggestion suggestion)
    {
        _pendingSuggestion = suggestion;
        Raise(nameof(SuggestionVisible));
        Raise(nameof(SuggestionTitle));
        Raise(nameof(SuggestionDescription));
        Raise(nameof(SuggestionConfidence));
        Raise(nameof(SuggestionButtonText));
    }

    private void RefreshStates()
    {
        var currentId = _runtime.CurrentState.Id;
        States.Clear();
        foreach (var state in _runtime.States)
            States.Add(state);
        SelectedState = States.FirstOrDefault(s => s.Id == currentId);
        Raise(nameof(CurrentStateName));
        Raise(nameof(CurrentStateDescription));
    }

    private void RefreshAll()
    {
        _snapshot = _runtime.Snapshot;
        Raise(string.Empty);
    }

    private void AddMessage(string speaker, string text) =>
        ChatMessages.Add(new ChatMessageItem(
            string.IsNullOrWhiteSpace(speaker) ? text : text,
            false,
            DateTimeOffset.Now));

    private void AddMessage(bool IsUser, string text, bool system) =>
        ChatMessages.Add(new ChatMessageItem(text, IsUser, DateTimeOffset.Now));

    private void TrimChat()
    {
        while (ChatMessages.Count > 200)
            ChatMessages.RemoveAt(0);
    }

    private void Save()
    {
        try
        {
            _runtime.SaveSettings();
        }
        catch (Exception ex)
        {
            _log?.Warn($"保存设置失败：{ex.Message}");
        }
    }

    private void Post(Action action)
    {
        if (_dispatcher.CheckAccess())
            action();
        else
            _dispatcher.BeginInvoke(action);
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static string RiskText(Butler.Core.Policy.RiskLevel risk) => risk switch
    {
        Butler.Core.Policy.RiskLevel.Low => "低风险",
        Butler.Core.Policy.RiskLevel.Medium => "中风险",
        _ => "高风险"
    };

    private static string Trim(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        return text.Length <= 32 ? text : text[..32] + "…";
    }
}
