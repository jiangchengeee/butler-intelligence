using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Butler.Windows.Infrastructure;
using Microsoft.Win32;

namespace Butler.Windows.Services.Vpn;

/// <summary>Clash Verge 的安装、FlClash 配置迁移和启动校验。安装包随项目发布在 installers 目录。</summary>
public sealed class ClashVergeSetupService
{
    public const string InstallerFileName = "Clash.Verge_2.5.10_x64-setup.exe";
    public const string InstallerSha256 = "929DA9303B643B80CE309AB29F618E37A5562F515D1FA55EBF5B86C822504450";
    public const string Version = "2.5.10";

    private static readonly string[] InstallerUrls =
    {
        "https://github.com/clash-verge-rev/clash-verge-rev/releases/download/v2.5.10/Clash.Verge_2.5.10_x64-setup.exe",
        "https://mirror.ghproxy.com/https://github.com/clash-verge-rev/clash-verge-rev/releases/download/v2.5.10/Clash.Verge_2.5.10_x64-setup.exe"
    };

    private static readonly string[] FlClashProcessNames = { "flclash", "flclashcore", "flclashhelperservice" };

    private readonly IAppLog _log;
    private readonly ClashVergeSetupPaths _paths;
    private string? _migratedUid;
    private string? _migratedFileName;

    public ClashVergeSetupService(IAppLog log, ClashVergeSetupPaths? paths = null)
    {
        _log = log;
        _paths = paths ?? DefaultPaths();
    }

    public ClashVergeSetupPaths Paths => _paths;

    public static ClashVergeSetupPaths DefaultPaths()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        return new ClashVergeSetupPaths(
            InstallExeCandidates: new[]
            {
                Path.Combine(programFiles, "Clash Verge", "clash-verge.exe"),
                Path.Combine(programFilesX86, "Clash Verge", "clash-verge.exe"),
                Path.Combine(localAppData, "Programs", "clash-verge", "clash-verge.exe")
            },
            DataDir: Path.Combine(appData, "io.github.clash-verge-rev.clash-verge-rev"),
            FlClashDataDir: Path.Combine(appData, "com.follow", "clash"),
            FlClashExeCandidates: new[]
            {
                Path.Combine(programFiles, "FlClash", "FlClash.exe"),
                Path.Combine(programFilesX86, "FlClash", "FlClash.exe"),
                Path.Combine(localAppData, "FlClash", "FlClash.exe")
            },
            InstallerBaseDirs: new[]
            {
                Path.Combine(AppContext.BaseDirectory, "installers"),
                AppContext.BaseDirectory,
                Path.Combine(localAppData, "Butler", "installers")
            });
    }

    public bool IsInstalled() => _paths.InstallExeCandidates.Any(File.Exists);

    public string? InstalledExe() => _paths.InstallExeCandidates.FirstOrDefault(File.Exists);

    public bool IsFlClashPresent() =>
        _paths.FlClashExeCandidates.Any(File.Exists)
        || Directory.Exists(_paths.FlClashDataDir);

    public static bool IsFlClashProcessRunning() =>
        Process.GetProcesses().Any(p =>
            FlClashProcessNames.Contains(ForegroundAppClassifier.Normalize(p.ProcessName)));

    public static bool IsClashVergeRunning() =>
        Process.GetProcessesByName("clash-verge").Length > 0
        || Process.GetProcessesByName("verge-mihomo").Length > 0;

    /// <summary>装好后开机场景：确保 Clash Verge 在跑、抢回 VPN，关掉 FlClash。</summary>
    public async Task<bool> EnsurePreferredAsync(Action<string>? progress, CancellationToken ct)
    {
        if (!IsInstalled())
            return false;

        RegisterClashVergeAutostart();
        RemoveFlClashAutostart();

        if (!IsClashVergeRunning())
        {
            progress?.Invoke("Clash Verge 已安装但没在运行，正在启动…");
            StartApp();
        }

        var controllerOk = await WaitControllerAsync(ct);
        if (controllerOk && IsFlClashProcessRunning())
        {
            progress?.Invoke("已切回 Clash Verge，正在关闭 FlClash…");
            StopFlClash();
        }

        return controllerOk;
    }

    private void RegisterClashVergeAutostart()
    {
        try
        {
            var exe = InstalledExe();
            if (exe is null)
                return;

            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            key?.SetValue("ClashVerge", $"\"{exe}\"");
            _log.Info("已注册 Clash Verge 开机自启");
        }
        catch (Exception ex)
        {
            _log.Warn($"注册 Clash Verge 开机自启失败：{ex.Message}");
        }
    }

    private void RemoveFlClashAutostart()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null)
                return;

            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is string value
                    && value.Contains("FlClash", StringComparison.OrdinalIgnoreCase))
                {
                    key.DeleteValue(name, throwOnMissingValue: false);
                    _log.Info($"已移除 FlClash 开机自启项：{name}");
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"移除 FlClash 开机自启失败：{ex.Message}");
        }
    }

    /// <summary>找到随项目发布的安装包，并校验 SHA256；找不到或损坏返回 null。</summary>
    public string? FindInstaller()
    {
        foreach (var baseDir in _paths.InstallerBaseDirs)
        {
            var path = Path.Combine(baseDir, InstallerFileName);
            if (!File.Exists(path))
                continue;

            if (VerifySha256(path))
                return path;

            _log.Warn($"Clash Verge 安装包校验失败，已忽略：{path}");
        }

        return null;
    }

    /// <summary>从 GitHub Releases（镜像兜底）下载安装包到本地缓存目录，校验 SHA256。</summary>
    public async Task<string?> DownloadInstallerAsync(Action<string>? progress, CancellationToken ct)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Butler", "installers");
        Directory.CreateDirectory(dir);

        var target = Path.Combine(dir, InstallerFileName);
        if (File.Exists(target) && VerifySha256(target))
            return target;

        foreach (var url in InstallerUrls)
        {
            if (await TryDownloadAsync(url, target, useProxy: false, progress, ct))
                return target;
            if (await TryDownloadAsync(url, target, useProxy: true, progress, ct))
                return target;
        }

        return null;
    }

    private async Task<bool> TryDownloadAsync(
        string url, string target, bool useProxy, Action<string>? progress, CancellationToken ct)
    {
        try
        {
            progress?.Invoke("正在下载 Clash Verge 安装包（约 57MB），视网速 1~3 分钟…");

            var handler = new System.Net.Http.SocketsHttpHandler { UseProxy = true };
            if (useProxy)
            {
                var clash = ClashVergeConfigReader.Read();
                if (clash.MixedPort > 0)
                    handler.Proxy = new System.Net.WebProxy($"http://127.0.0.1:{clash.MixedPort}");
                else
                    return false;
            }
            else
            {
                handler.UseProxy = false;
            }

            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return false;

            var total = response.Content.Headers.ContentLength ?? 0;
            var part = target + ".part";
            await using (var src = await response.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(part))
            {
                var buffer = new byte[64 * 1024];
                long done = 0;
                var lastReport = DateTimeOffset.MinValue;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (total > 0 && DateTimeOffset.Now - lastReport > TimeSpan.FromSeconds(10))
                    {
                        lastReport = DateTimeOffset.Now;
                        progress?.Invoke($"安装包下载中：{done * 100 / total}%");
                    }
                }
            }

            File.Move(part, target, overwrite: true);
            if (VerifySha256(target))
            {
                progress?.Invoke("安装包下载完成。");
                return true;
            }

            File.Delete(target);
            return false;
        }
        catch (Exception ex)
        {
            _log.Warn($"下载安装包失败（{url}）：{ex.Message}");
            return false;
        }
    }
    public async Task<ClashVergeSetupOutcome> EnsureSetupAsync(
        bool installAllowed,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        if (IsInstalled())
        {
            progress?.Invoke("Clash Verge 已经安装。");
            return ClashVergeSetupOutcome.AlreadyInstalled;
        }

        if (!installAllowed)
        {
            progress?.Invoke("没有找到 Clash Verge，且当前不允许自动安装。");
            return ClashVergeSetupOutcome.Failed;
        }

        var installer = FindInstaller();
        if (installer is null)
        {
            // 安装包不再随源码仓库分发：现场从 GitHub Releases 下载（失败切镜像/代理）。
            installer = await DownloadInstallerAsync(progress, ct);
        }

        if (installer is null)
        {
            progress?.Invoke($"没有找到 Clash Verge {Version} 安装包，自动下载也失败了；"
                             + "可以运行 scripts/bootstrap-clashverge.ps1 预下载。");
            return ClashVergeSetupOutcome.Failed;
        }

        progress?.Invoke($"正在安装 Clash Verge {Version}，弹出 UAC 授权框时请点「是」…");
        var installerProcess = StartSilentInstall(installer);
        if (installerProcess is null)
        {
            progress?.Invoke("安装没有完成：可能取消了 UAC 授权。");
            return ClashVergeSetupOutcome.Failed;
        }

        // 必须等安装器退出：exe 文件在安装中途就会出现，但它还在被写入，
        // 急着启动会报“另一个程序正在使用此文件”。
        await Task.Run(() => installerProcess.WaitForExit(240000), ct);
        try { installerProcess.Dispose(); } catch { /* 已退出 */ }

        for (var i = 0; i < 30 && !IsInstalled(); i++)
        {
            if (ct.IsCancellationRequested)
                return ClashVergeSetupOutcome.Failed;
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }

        if (!IsInstalled())
        {
            progress?.Invoke("Clash Verge 安装超时；可以手动运行 installers 里的安装包。");
            return ClashVergeSetupOutcome.Failed;
        }

        // 装好就连开机自启、开机设置一起配置好，不用用户再点任何东西。
        RegisterClashVergeAutostart();
        RemoveFlClashAutostart();

        progress?.Invoke("安装完成，正在把 FlClash 的订阅配置迁移过去…");
        WriteVergeConfig();
        MigrateFlClashProfile();

        progress?.Invoke("正在启动 Clash Verge…");
        StartApp();

        // Clash Verge 第一次启动会初始化自己的配置目录，并会把我们预写的
        // profiles.yaml 覆盖成空模板；等它初始化完再优雅退出、重写、重启生效。
        await Task.Delay(TimeSpan.FromSeconds(6), ct);
        StopApp();
        RewriteProfilesYaml();

        // 刚装好的头一两次启动偶尔还会把 profiles.yaml 再刷成空模板，
        // 所以按“启动 → 校验 ≥20 个节点 → 失败就退出重写重启”最多试 3 次，直到收敛。
        var controllerOk = false;
        for (var attempt = 0; attempt < 3 && !controllerOk; attempt++)
        {
            if (attempt > 0)
            {
                StopApp();
                RewriteProfilesYaml();
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }

            StartApp();
            controllerOk = await WaitControllerAsync(ct);
        }

        // 刚装完的前几分钟，Clash Verge 的首次初始化偶尔还会把 profiles.yaml
        // 刷回空模板；让它多跑一会儿（初始化完成）再优雅重启一次，实测可收敛。
        if (!controllerOk)
        {
            progress?.Invoke("Clash Verge 正在完成首次初始化，稍后再确认一次…");
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            StopApp();
            RewriteProfilesYaml();
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            StartApp();
            controllerOk = await WaitControllerAsync(ct);
        }

        progress?.Invoke(controllerOk
            ? "Clash Verge 已启动，外部控制端口已就绪。"
            : "Clash Verge 已启动；外部控制端口稍后再确认。");

        return ClashVergeSetupOutcome.Installed;
    }

    /// <summary>把 FlClash 当前生效的订阅 YAML 复制为 Clash Verge 的 local 配置。</summary>
    public bool MigrateFlClashProfile()
    {
        var source = PickFlClashProfile();
        if (source is null)
        {
            _log.Info("没有找到 FlClash 的订阅配置，跳过迁移");
            return false;
        }

        var profilesDir = Path.Combine(_paths.DataDir, "profiles");
        Directory.CreateDirectory(profilesDir);

        var uid = "F" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var fileName = uid + ".yaml";
        var target = Path.Combine(profilesDir, fileName);

        File.Copy(source, target, overwrite: true);
        WriteProfilesYaml(profilesDir, uid, fileName);
        _migratedUid = uid;
        _migratedFileName = fileName;
        _log.Info($"FlClash 配置已迁移为 Clash Verge local 配置：{uid}");
        return true;
    }

    /// <summary>Clash Verge 首次启动会把 profiles.yaml 重置，这里按已迁移的 uid 重写。</summary>
    public bool RewriteProfilesYaml()
    {
        if (string.IsNullOrWhiteSpace(_migratedUid) || string.IsNullOrWhiteSpace(_migratedFileName))
            return false;

        WriteProfilesYaml(Path.Combine(_paths.DataDir, "profiles"), _migratedUid, _migratedFileName);
        _log.Info($"Clash Verge profiles.yaml 已按 {_migratedUid} 重写");
        return true;
    }

    public void StopApp()
    {
        foreach (var p in Process.GetProcessesByName("clash-verge").Concat(Process.GetProcessesByName("verge-mihomo")))
        {
            try { if (!p.HasExited) p.CloseMainWindow(); } catch { }
        }

        // 等它自己退出：Clash Verge 退出时会把当前状态写回 profiles.yaml，
        // 只有它写完之后我们再写，重写的结果才能保住。
        for (var i = 0; i < 40; i++)
        {
            var alive = Process.GetProcessesByName("clash-verge")
                .Concat(Process.GetProcessesByName("verge-mihomo"))
                .Any(p => !p.HasExited);
            if (!alive)
                break;
            Thread.Sleep(250);
        }

        foreach (var p in Process.GetProcessesByName("clash-verge").Concat(Process.GetProcessesByName("verge-mihomo")))
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
        }
    }

    public void WriteVergeConfig()
    {
        Directory.CreateDirectory(_paths.DataDir);
        var yaml =
            "# Clash Verge Config（Butler 自动生成）\n" +
            "language: zh\n" +
            "theme_mode: system\n" +
            "enable_tun_mode: false\n" +
            "enable_auto_launch: true\n" +
            "enable_silent_start: true\n" +
            "enable_system_proxy: false\n" +
            "enable_proxy_guard: false\n" +
            "enable_external_controller: true\n" +
            "verge_mixed_port: 7897\n" +
            "verge_socks_port: 7898\n" +
            "verge_port: 7899\n" +
            "traffic_graph: true\n" +
            "start_page: /\n";
        File.WriteAllText(Path.Combine(_paths.DataDir, "verge.yaml"), yaml, new UTF8Encoding(false));
    }

    public void StartApp()
    {
        var exe = InstalledExe();
        if (exe is null)
            return;

        // 安装器刚退出时文件可能还没完全释放，重试几次。
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                _log.Warn($"启动 Clash Verge 失败（第 {attempt + 1} 次）：{ex.Message}");
                Thread.Sleep(1500);
            }
        }
    }

    /// <summary>迁移完成后关闭 FlClash，避免两套代理同时占用系统。</summary>
    public void StopFlClash()
    {
        var targets = Process.GetProcesses()
            .Where(p => FlClashProcessNames.Contains(ForegroundAppClassifier.Normalize(p.ProcessName)))
            .ToList();
        if (targets.Count == 0)
            return;

        foreach (var p in targets)
        {
            try
            {
                if (!p.HasExited)
                    p.CloseMainWindow();
            }
            catch
            {
                // 无窗口或权限不足，忽略。
            }
        }

        Thread.Sleep(1500);
        foreach (var p in targets)
        {
            try
            {
                if (!p.HasExited)
                    p.Kill();
            }
            catch
            {
                // 已退出。
            }
        }

        _log.Info($"已关闭 {targets.Count} 个 FlClash 进程");
    }

    private async Task<bool> WaitControllerAsync(CancellationToken ct)
    {
        for (var i = 0; i < 22; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            var config = ClashVergeConfigReader.Read(Path.Combine(_paths.DataDir, "clash-verge.yaml"));
            try
            {
                using var probe = ClashVpnController.CreateHttpClient(config.ControllerUrl, config.Secret);
                probe.Timeout = TimeSpan.FromMilliseconds(1500);
                using var version = await probe.GetAsync("version", ct);
                if (!version.IsSuccessStatusCode)
                    continue;

                // 光有 /version 不够：确认迁移的订阅（几十个节点组）真的被核心加载了。
                using var proxies = await probe.GetAsync("proxies", ct);
                if (!proxies.IsSuccessStatusCode)
                    continue;

                using var doc = JsonDocument.Parse(await proxies.Content.ReadAsStringAsync(ct));
                var count = doc.RootElement.TryGetProperty("proxies", out var root)
                    ? root.EnumerateObject().Count()
                    : 0;
                if (count >= 20)
                    return true;
            }
            catch
            {
                // 核心还没起来，继续等。
            }
        }

        return false;
    }

    private string? PickFlClashProfile()
    {
        var profilesDir = Path.Combine(_paths.FlClashDataDir, "profiles");
        if (!Directory.Exists(profilesDir))
            return null;

        foreach (var file in Directory.EnumerateFiles(profilesDir, "*.yaml")
                     .OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try
            {
                var info = new FileInfo(file);
                if (info.Length < 5 * 1024)
                    continue;

                var text = File.ReadAllText(file);
                if (!text.Contains("proxies:", StringComparison.Ordinal))
                    continue;

                return file;
            }
            catch
            {
                // 读不了就试下一个。
            }
        }

        return null;
    }

    private static void WriteProfilesYaml(string profilesDir, string uid, string fileName)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Profiles Config for Clash Verge");
        builder.AppendLine();
        builder.AppendLine($"current: {uid}");
        builder.AppendLine("items:");
        builder.AppendLine($"- uid: {uid}");
        builder.AppendLine("  type: local");
        builder.AppendLine("  name: FlClash 迁移");
        builder.AppendLine("  desc: 由 Butler 自动迁移");
        builder.AppendLine($"  file: {fileName}");
        builder.AppendLine($"  updated: {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");

        File.WriteAllText(Path.Combine(profilesDir, "profiles.yaml"), builder.ToString(), new UTF8Encoding(false));
    }

    private Process? StartSilentInstall(string installer)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(installer)
            {
                Arguments = "/S",
                UseShellExecute = true,
                Verb = "runas"
            });
        }
        catch (Exception ex)
        {
            _log.Error($"启动 Clash Verge 安装器失败：{ex.Message}");
            return null;
        }
    }

    private static bool VerifySha256(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(hash, InstallerSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

public sealed record ClashVergeSetupPaths(
    string[] InstallExeCandidates,
    string DataDir,
    string FlClashDataDir,
    string[] FlClashExeCandidates,
    string[] InstallerBaseDirs);

public enum ClashVergeSetupOutcome
{
    AlreadyInstalled,
    Installed,
    Failed
}
