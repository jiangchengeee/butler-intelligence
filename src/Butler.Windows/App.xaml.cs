using System.Text;
using System.Windows;
using System.Windows.Threading;
using Butler.Server;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;
using Butler.Windows.Services;
using Butler.Windows.Tray;
using Butler.Windows.ViewModels;

namespace Butler.Windows;

public partial class App : System.Windows.Application
{
    private Mutex? _mutex;
    private bool _ownsMutex;
    private bool _exitStarted;
    private FileAppLog? _log;
    private SettingsStore? _settingsStore;
    private AppSettings? _settings;
    private ButlerRuntime? _runtime;
    private MainWindow? _window;
    private TrayController? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        _ = StartAsync(e.Args);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _tray?.Dispose();
            if (_ownsMutex)
                _mutex?.ReleaseMutex();
            _mutex?.Dispose();
        }
        catch
        {
            // 退出阶段的清理失败不再上报。
        }

        base.OnExit(e);
    }

    private async Task StartAsync(string[] args)
    {
        _log = FileAppLog.CreateDefault();
        _log.Info("Butler 启动");

        var created = false;
        _mutex = new Mutex(true, @"Local\ButlerIntelligence.SingleInstance", out created);
        if (!created)
        {
            System.Windows.MessageBox.Show(
                "Butler 已经在运行了，请到系统托盘里找它。",
                "Butler",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _ownsMutex = true;
        var background = args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));
        var selfTest = args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
        var smoke = args.Any(a => a.Equals("--smoke", StringComparison.OrdinalIgnoreCase));

        try
        {
            _settingsStore = new SettingsStore();
            _settings = _settingsStore.Load();

            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Butler");
            Directory.CreateDirectory(dataDir);

            var deepSeekKey = !string.IsNullOrWhiteSpace(_settings.DeepSeekApiKey)
                ? _settings.DeepSeekApiKey
                : Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");

            var backend = new ButlerBackendOptions(
                DbPath: Path.Combine(dataDir, "butler.db"),
                OllamaEnabled: _settings.OllamaEnabled,
                OllamaBaseUrl: _settings.OllamaBaseUrl,
                OllamaModel: _settings.OllamaModel,
                OllamaKeepAlive: _settings.OllamaKeepAlive,
                DeepSeekApiKey: deepSeekKey);

            var services = ButlerServices.Create(backend);
            _runtime = new ButlerRuntime(_settings, _settingsStore, _log, services);
            await _runtime.StartAsync();

            if (selfTest)
            {
                var code = await RunSelfTestAsync(_runtime);
                await _runtime.DisposeAsync();
                _runtime = null;
                Shutdown(code);
                return;
            }

            var viewModel = new MainViewModel(_runtime, _settings, _log);
            _window = new MainWindow(viewModel);
            _tray = new TrayController(_runtime, ShowWindow, ExitApplication, _log);

            _runtime.SuggestionRaised += OnSuggestionRaised;
            _runtime.StateChanged += _ => _tray?.RefreshStates();

            _window.Show();
            if (_settings.StartMinimized)
            {
                // 只有用户明确勾了「启动时最小化」才收进任务栏。
                _window.WindowState = System.Windows.WindowState.Minimized;
            }
            else
            {
                // 开机自启（--background）也把悬浮窗正常显示出来。
                _window.Activate();
            }

            _log.Info($"界面已就绪（{(background ? "后台" : "前台")}启动）");

            if (smoke)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(8));
                    Dispatcher.Invoke(ExitApplication);
                });
            }
        }
        catch (Exception ex)
        {
            _log.Error("启动失败", ex);
            System.Windows.MessageBox.Show(
                "Butler 启动失败：\n" + ex.Message +
                "\n\n日志：%APPDATA%\\Butler\\logs\\butler.log",
                "Butler",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void ShowWindow()
    {
        if (_window is null)
            return;

        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
        if (_settings is not null)
            _window.Topmost = _settings.AlwaysOnTop;
    }

    private void OnSuggestionRaised(ButlerSuggestion suggestion)
    {
        void Handle()
        {
            var minimized = _window is null
                            || !_window.IsVisible
                            || _window.WindowState == System.Windows.WindowState.Minimized;

            if (!minimized)
                return;

            // 出题/看解析这种需要点的提醒：把悬浮窗弹出来，再发一个托盘气泡。
            if (suggestion.Kind is ButlerSuggestionKind.LearningQuiz or ButlerSuggestionKind.QuizExplain)
            {
                ShowWindow();
                _window?.Activate();
            }

            _tray?.ShowBalloon(suggestion.Title, suggestion.Description);
        }

        // 建议事件来自后台线程，窗口操作必须回到 UI 线程。
        if (Dispatcher.CheckAccess())
            Handle();
        else
            Dispatcher.BeginInvoke(Handle);
    }

    private async void ExitApplication()
    {
        try
        {
            if (_exitStarted)
                return;

            _exitStarted = true;
            _tray?.Dispose();
            _tray = null;

            if (_window is not null)
            {
                _window.ForceClose();
                _window = null;
            }

            if (_runtime is not null)
            {
                try
                {
                    await _runtime.DisposeAsync();
                }
                catch (Exception ex)
                {
                    _log?.Error("退出时清理失败", ex);
                }

                _runtime = null;
            }

            try
            {
                Shutdown();
            }
            catch (Exception ex)
            {
                _log?.Error("退出时 Shutdown 失败", ex);
            }
        }
        catch (Exception ex)
        {
            _log?.Error("退出流程异常", ex);
            try { Shutdown(); } catch { /* 退出阶段最后兜底 */ }
        }
    }

    private async Task<int> RunSelfTestAsync(ButlerRuntime runtime)
    {
        var report = new StringBuilder();
        var ok = true;

        try
        {
            // 等待 metrics / foreground 循环跑一轮。
            await Task.Delay(TimeSpan.FromSeconds(7));

            if (string.IsNullOrWhiteSpace(runtime.ApiUrl))
            {
                ok = false;
                report.Append("api=missing;");
            }
            else
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                var health = await http.GetStringAsync(runtime.ApiUrl + "/health");
                report.Append($"api={runtime.ApiUrl};health={health};");
            }

            report.Append($"state={runtime.CurrentState.Name};");
            report.Append($"snapshot={(runtime.Snapshot is null ? "null" : "ok")};");
            if (runtime.Snapshot is null)
                ok = false;
        }
        catch (Exception ex)
        {
            ok = false;
            report.Append("exception=").Append(ex.Message).Append(';');
        }

        var line = $"SELFTEST {(ok ? "OK" : "FAIL")} {report}";
        _log?.Info(line);
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Butler", "selftest.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, line + Environment.NewLine);
        }
        catch
        {
            // 自检结果写不进文件也不影响退出码。
        }

        return ok ? 0 : 1;
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Error("未处理的界面异常", e.Exception);
        System.Windows.MessageBox.Show(
            "Butler 遇到一个错误，已经记录到日志：\n" + e.Exception.Message,
            "Butler",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }
}
