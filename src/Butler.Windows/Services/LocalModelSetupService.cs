using System.Diagnostics;
using System.Text.Json;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;

namespace Butler.Windows.Services;

/// <summary>本地小模型（Ollama + qwen2.5:3b）的安装、启动、下载与状态检查。</summary>
public sealed class LocalModelSetupService
{
    private readonly IAppLog _log;
    private readonly Func<AppSettings> _settings;
    private string _statusText = "未检查";
    private static int _pullInProgress;

    public LocalModelSetupService(IAppLog log, Func<AppSettings> settings)
    {
        _log = log;
        _settings = settings;
    }

    public string StatusText => _statusText;

    public static string? FindOllamaExe()
    {
        var local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama.exe");
        if (File.Exists(local))
            return local;

        try
        {
            var start = new ProcessStartInfo("cmd.exe", "/c where ollama")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var process = Process.Start(start);
            var output = process?.StandardOutput.ReadToEnd();
            process?.WaitForExit(5000);
            var first = output?.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).FirstOrDefault(File.Exists);
            if (first is not null)
                return first;
        }
        catch
        {
            // where 不可用时退回 PATH 扫描。
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "ollama.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // 无效路径段忽略。
            }
        }

        return null;
    }

    public async Task RefreshStatusAsync(CancellationToken ct = default)
    {
        var exe = FindOllamaExe();
        if (exe is null)
        {
            _statusText = "本地模型未安装（缺少 Ollama）";
            return;
        }

        if (!await IsServerUpAsync(ct))
        {
            _statusText = "Ollama 已安装，服务未启动";
            return;
        }

        var model = _settings().OllamaModel;
        _statusText = await HasModelAsync(model, ct)
            ? $"本地模型就绪：{model}"
            : $"Ollama 运行中，模型 {model} 未下载";
    }

    /// <summary>安装 Ollama（缺失时）→ 启动服务 → 下载模型，返回状态文字。</summary>
    public async Task<string> EnsureAsync(
        bool installAllowed,
        bool pullAllowed,
        Action<string>? progress,
        CancellationToken ct)
    {
        var exe = FindOllamaExe();
        if (exe is null)
        {
            if (!installAllowed)
            {
                await RefreshStatusAsync(ct);
                return _statusText;
            }

            progress?.Invoke("正在安装 Ollama（winget 静默安装，稍等）…");
            if (!await InstallViaWingetAsync(ct))
                return "Ollama 安装失败，请手动安装后点「部署/检查本地模型」重试";

            exe = FindOllamaExe();
            if (exe is null)
                return "Ollama 安装完成但没找到 ollama.exe，请重启 Butler 再试";
        }

        if (!await IsServerUpAsync(ct))
        {
            progress?.Invoke("正在启动 Ollama 服务…");
            StartServe(exe);
            for (var i = 0; i < 30 && !await IsServerUpAsync(ct); i++)
                await Task.Delay(500, ct);
        }

        var model = _settings().OllamaModel;
        if (!await HasModelAsync(model, ct))
        {
            if (!pullAllowed)
            {
                await RefreshStatusAsync(ct);
                return _statusText;
            }

            if (Interlocked.CompareExchange(ref _pullInProgress, 1, 0) == 0)
            {
                try
                {
                    progress?.Invoke($"正在下载本地模型 {model}（约 2GB，视网速几分钟）…");
                    if (!await PullModelAsync(exe, model, progress, ct))
                        return $"下载模型 {model} 失败，请稍后重试";
                }
                finally
                {
                    Interlocked.Exchange(ref _pullInProgress, 0);
                }
            }
            else
            {
                progress?.Invoke($"模型 {model} 已经在下载中，等它完成…");
                for (var i = 0; i < 360 && !await HasModelAsync(model, ct); i++)
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }

        await RefreshStatusAsync(ct);
        return _statusText;
    }

    private async Task<bool> InstallViaWingetAsync(CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("winget.exe")
            {
                Arguments = "install --id Ollama.Ollama --accept-source-agreements --accept-package-agreements --silent --disable-interactivity",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null)
                return false;

            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromMinutes(10));
            await Task.WhenAll(stdout, stderr);

            _log.Info($"winget install Ollama exit={process.ExitCode}");
            return process.ExitCode == 0;
        }
        catch (Exception ex)
        {
            _log.Error("winget 安装 Ollama 失败", ex);
            return false;
        }
    }

    private static void StartServe(string exe)
    {
        try
        {
            Process.Start(new ProcessStartInfo(exe, "serve")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            })?.Dispose();
        }
        catch
        {
            // 已经由 Ollama 桌面应用托管服务。
        }
    }

    private async Task<bool> IsServerUpAsync(CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var response = await http.GetAsync(
                $"{_settings().OllamaBaseUrl.TrimEnd('/')}/api/tags", ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> HasModelAsync(string model, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await http.GetAsync(
                $"{_settings().OllamaBaseUrl.TrimEnd('/')}/api/tags", ct);
            if (!response.IsSuccessStatusCode)
                return false;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("models", out var models))
                return false;

            return models.EnumerateArray().Any(m =>
                string.Equals(m.GetProperty("name").GetString(), model, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> PullModelAsync(string exe, string model, Action<string>? progress, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, $"pull {model}")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null)
                return false;

            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            var lastReport = DateTimeOffset.MinValue;

            // 拉取是长任务：最多每 5 分钟报一次进度，避免聊天刷屏。
            while (!process.HasExited)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                if (DateTimeOffset.Now - lastReport > TimeSpan.FromMinutes(5))
                {
                    lastReport = DateTimeOffset.Now;
                    progress?.Invoke($"模型 {model} 仍在下载中，请稍候…");
                }
            }

            await Task.WhenAll(stdout, stderr);
            var text = await stdout;
            _log.Info($"ollama pull {model} exit={process.ExitCode}");
            if (process.ExitCode != 0)
                _log.Warn($"ollama pull 输出：{text[^500..]}");
            return process.ExitCode == 0;
        }
        catch (Exception ex)
        {
            _log.Error("拉取本地模型失败", ex);
            return false;
        }
    }
}
