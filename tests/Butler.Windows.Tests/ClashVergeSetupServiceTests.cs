using Butler.Windows.Infrastructure;
using Butler.Windows.Services.Vpn;

namespace Butler.Windows.Tests;

public class ClashVergeSetupServiceTests : IDisposable
{
    private readonly string _dir = TestPaths.NewDir("cv-setup");
    private readonly ClashVergeSetupPaths _paths;

    public ClashVergeSetupServiceTests()
    {
        _paths = new ClashVergeSetupPaths(
            InstallExeCandidates: new[] { Path.Combine(_dir, "install", "clash-verge.exe") },
            DataDir: Path.Combine(_dir, "cvdata"),
            FlClashDataDir: Path.Combine(_dir, "flclash"),
            FlClashExeCandidates: new[] { Path.Combine(_dir, "flclash", "FlClash.exe") },
            InstallerBaseDirs: new[] { Path.Combine(_dir, "bundle", "installers") });
    }

    private ClashVergeSetupService Create() => new(NullAppLog.Instance, _paths);

    [Fact]
    public void IsInstalled_TrueWhenExeExists()
    {
        var service = Create();
        Assert.False(service.IsInstalled());

        Directory.CreateDirectory(Path.GetDirectoryName(_paths.InstallExeCandidates[0])!);
        File.WriteAllText(_paths.InstallExeCandidates[0], "exe");
        Assert.True(service.IsInstalled());
    }

    [Fact]
    public void IsFlClashPresent_WithExeOrDataDir()
    {
        var service = Create();
        Assert.False(service.IsFlClashPresent());

        Directory.CreateDirectory(Path.GetDirectoryName(_paths.FlClashExeCandidates[0])!);
        File.WriteAllText(_paths.FlClashExeCandidates[0], "exe");
        Assert.True(service.IsFlClashPresent());
    }

    [Fact]
    public void FindInstaller_RejectsWrongSha256()
    {
        var service = Create();
        var baseDir = _paths.InstallerBaseDirs[0];
        Directory.CreateDirectory(baseDir);
        var file = Path.Combine(baseDir, ClashVergeSetupService.InstallerFileName);
        File.WriteAllText(file, "不是真正的安装包");

        Assert.Null(service.FindInstaller());
    }

    [Fact]
    public void MigrateFlClashProfile_WritesProfilesYaml()
    {
        var service = Create();
        var flProfiles = Path.Combine(_paths.FlClashDataDir, "profiles");
        Directory.CreateDirectory(flProfiles);
        var padding = string.Join('\n', Enumerable.Repeat("# padding line to make the file look like a real subscription", 200));
        File.WriteAllText(Path.Combine(flProfiles, "subscription.yaml"),
            $"proxies:\n  - name: 香港HK-HY2\nrules:\n{padding}\n");

        Assert.True(service.MigrateFlClashProfile());

        var cvProfiles = Path.Combine(_paths.DataDir, "profiles");
        var yaml = File.ReadAllText(Path.Combine(cvProfiles, "profiles.yaml"));
        Assert.Contains("current: F", yaml);
        Assert.Contains("name: FlClash 迁移", yaml);
        Assert.Contains("type: local", yaml);

        var profile = Directory.GetFiles(cvProfiles, "F*.yaml").Single();
        Assert.Contains("香港HK-HY2", File.ReadAllText(profile));
    }

    [Fact]
    public void MigrateFlClashProfile_WithoutSource_ReturnsFalse()
    {
        var service = Create();
        Assert.False(service.MigrateFlClashProfile());
    }

    [Fact]
    public void WriteVergeConfig_EnablesExternalController()
    {
        var service = Create();
        service.WriteVergeConfig();

        var yaml = File.ReadAllText(Path.Combine(_paths.DataDir, "verge.yaml"));
        Assert.Contains("enable_external_controller: true", yaml);
        Assert.Contains("enable_auto_launch: true", yaml);
        Assert.Contains("enable_silent_start: true", yaml);
        Assert.Contains("enable_system_proxy: false", yaml);
        Assert.Contains("enable_proxy_guard: false", yaml);
        Assert.Contains("enable_tun_mode: false", yaml);
        Assert.Contains("verge_mixed_port: 7897", yaml);
        Assert.Contains("verge_socks_port: 7898", yaml);
        Assert.Contains("language: zh", yaml);
    }

    [Fact]
    public async Task EnsureSetup_ReturnsAlreadyInstalled_WhenExeExists()
    {
        var service = Create();
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.InstallExeCandidates[0])!);
        File.WriteAllText(_paths.InstallExeCandidates[0], "exe");

        var outcome = await service.EnsureSetupAsync(installAllowed: true);

        Assert.Equal(ClashVergeSetupOutcome.AlreadyInstalled, outcome);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}
