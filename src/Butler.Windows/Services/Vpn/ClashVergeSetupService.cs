using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services.Vpn;

/// <summary>Clash Verge 的安装、FlClash 配置迁移和启动校验。安装包随项目发布在 installers 目录。</summary>
public sealed class ClashVergeSetupService
{
    public const string InstallerFileName = "Clash.Verge_2.5.10_x64-setup.exe";
    public const string InstallerSha256 = "929DA9303B643B80CE309AB29F618E37A5562F515D1FA55EBF5B86C822504450";
    public const string Version = "2.5.10";

    private static readonly string[] FlClashProcessNames = { "flclash", "flclashcore", "flclashhelperservice" };

    private readonly IAppLog _log;
    private readonly ClashVergeSetupPaths _paths;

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
                AppContext.BaseDirectory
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

    /// <summary>安装（静默，UAC 授权由系统弹窗）、迁移 FlClash 配置、启动并校验 external-controller。</summary>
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
            progress?.Invoke($"没有找到 Clash Verge {Version} 安装包（installers\\{InstallerFileName}），请先放到程序目录。");
            return ClashVergeSetupOutcome.Failed;
        }

        progress?.Invoke($"正在安装 Clash Verge {Version}，弹出 UAC 授权框时请点「是」…");
        if (!StartSilentInstall(installer))
        {
            progress?.Invoke("安装没有完成：可能取消了 UAC 授权。");
            return ClashVergeSetupOutcome.Failed;
        }

        for (var i = 0; i < 90 && !IsInstalled(); i++)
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

        progress?.Invoke("安装完成，正在把 FlClash 的订阅配置迁移过去…");
        MigrateFlClashProfile();
        WriteVergeConfig();

        progress?.Invoke("正在启动 Clash Verge…");
        StartApp();

        var controllerOk = await WaitControllerAsync(ct);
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
        _log.Info($"FlClash 配置已迁移为 Clash Verge local 配置：{uid}");
        return true;
    }

    public void WriteVergeConfig()
    {
        Directory.CreateDirectory(_paths.DataDir);
        var yaml =
            "# Clash Verge Config（Butler 自动生成）\n" +
            "enable_tun_mode: false\n" +
            "enable_auto_launch: true\n" +
            "enable_silent_start: true\n" +
            "enable_system_proxy: false\n" +
            "enable_proxy_guard: false\n" +
            "enable_external_controller: true\n" +
            "verge_mixed_port: 7897\n" +
            "language: zh\n" +
            "theme_mode: system\n";
        File.WriteAllText(Path.Combine(_paths.DataDir, "verge.yaml"), yaml, new UTF8Encoding(false));
    }

    public void StartApp()
    {
        var exe = InstalledExe();
        if (exe is null)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            _log.Warn($"启动 Clash Verge 失败：{ex.Message}");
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
        for (var i = 0; i < 8; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            var config = ClashVergeConfigReader.Read(Path.Combine(_paths.DataDir, "clash-verge.yaml"));
            try
            {
                using var probe = ClashVpnController.CreateHttpClient(config.ControllerUrl, config.Secret);
                probe.Timeout = TimeSpan.FromMilliseconds(1500);
                using var response = await probe.GetAsync("version", ct);
                if (response.IsSuccessStatusCode)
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

    private bool StartSilentInstall(string installer)
    {
        try
        {
            Process.Start(new ProcessStartInfo(installer)
            {
                Arguments = "/S",
                UseShellExecute = true,
                Verb = "runas"
            })?.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"启动 Clash Verge 安装器失败：{ex.Message}");
            return false;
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
