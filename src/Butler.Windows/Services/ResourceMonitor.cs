using System.Diagnostics;
using Butler.Windows.Infrastructure;
using Butler.Windows.Interop;
using Butler.Windows.Models;

namespace Butler.Windows.Services;

public sealed record GpuSample(string Name, double UsedMb, double TotalMb);

public static class NvidiaSmiParser
{
    /// <summary>解析 nvidia-smi 的 name,memory.used,memory.total 一行输出。</summary>
    public static GpuSample? Parse(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var line = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0);

        if (line is null)
            return null;

        var parts = line.Split(',');
        if (parts.Length < 3)
            return null;

        var name = parts[0].Trim();
        if (!double.TryParse(parts[1].Trim(), out var used)
            || !double.TryParse(parts[2].Trim(), out var total))
            return null;

        return new GpuSample(name.Length == 0 ? "NVIDIA GPU" : name, used, total);
    }
}

/// <summary>每 N 秒采样一次显存 / CPU / 内存。nvidia-smi 不存在时自动降级为“不可用”。</summary>
public sealed class WindowsResourceMonitor
{
    private readonly IAppLog _log;
    private readonly object _gate = new();
    private ulong _lastIdle;
    private ulong _lastKernel;
    private ulong _lastUser;
    private bool _cpuPrimed;
    private bool _gpuMissingLogged;
    private double? _cachedVramUsed;
    private double? _cachedVramTotal;
    private string? _cachedGpuName;
    private DateTimeOffset _gpuCachedAt;

    public WindowsResourceMonitor(IAppLog log) => _log = log;

    public SystemSnapshot Sample()
    {
        lock (_gate)
        {
            var (vramUsed, vramTotal, gpuName) = GetGpu();
            var (ramUsed, ramTotal) = GetRam();
            var cpu = GetCpu();
            return new SystemSnapshot(
                DateTimeOffset.Now, vramUsed, vramTotal, cpu, ramUsed, ramTotal, gpuName);
        }
    }

    private (double? Used, double? Total, string? Name) GetGpu()
    {
        if (DateTimeOffset.UtcNow - _gpuCachedAt < TimeSpan.FromSeconds(10))
            return (_cachedVramUsed, _cachedVramTotal, _cachedGpuName);

        _gpuCachedAt = DateTimeOffset.UtcNow;
        var result = ProcessRunner.Run(
            "nvidia-smi",
            "--query-gpu=name,memory.used,memory.total --format=csv,noheader,nounits",
            TimeSpan.FromSeconds(3));

        var sample = result.ExitCode == 0 ? NvidiaSmiParser.Parse(result.StdOut) : null;
        if (sample is null)
        {
            if (!_gpuMissingLogged)
            {
                _gpuMissingLogged = true;
                _log.Info("未检测到 nvidia-smi，显存面板显示为不可用（非 NVIDIA 显卡时正常）。");
            }

            _cachedVramUsed = null;
            _cachedVramTotal = null;
            _cachedGpuName = null;
            return (null, null, null);
        }

        _cachedVramUsed = sample.UsedMb;
        _cachedVramTotal = sample.TotalMb;
        _cachedGpuName = sample.Name;
        return (sample.UsedMb, sample.TotalMb, sample.Name);
    }

    private static (ulong UsedMb, ulong TotalMb) GetRam()
    {
        var status = NativeMethods.MemoryStatusEx.Create();
        if (!NativeMethods.GlobalMemoryStatusEx(ref status))
            return (0, 0);

        const ulong mb = 1024 * 1024;
        return ((status.TotalPhys - status.AvailPhys) / mb, status.TotalPhys / mb);
    }

    private double? GetCpu()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
            return null;

        var idleTicks = idle.ToUInt64();
        var kernelTicks = kernel.ToUInt64();
        var userTicks = user.ToUInt64();

        if (!_cpuPrimed)
        {
            _lastIdle = idleTicks;
            _lastKernel = kernelTicks;
            _lastUser = userTicks;
            _cpuPrimed = true;
            return null;
        }

        var idleDelta = idleTicks - _lastIdle;
        var totalDelta = (kernelTicks - _lastKernel) + (userTicks - _lastUser);
        _lastIdle = idleTicks;
        _lastKernel = kernelTicks;
        _lastUser = userTicks;

        if (totalDelta == 0)
            return null;

        return Math.Clamp((1.0 - (double)idleDelta / totalDelta) * 100.0, 0, 100);
    }
}

public sealed record ProcessInfo(
    int Id,
    string Name,
    long WorkingSetBytes,
    DateTimeOffset? StartTime,
    bool HasWindow,
    string? WindowTitle);

public interface IProcessInventory
{
    IReadOnlyList<ProcessInfo> GetProcesses();
}

public sealed class WindowsProcessInventory : IProcessInventory
{
    public IReadOnlyList<ProcessInfo> GetProcesses()
    {
        var result = new List<ProcessInfo>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(process.ProcessName))
                        continue;

                    DateTimeOffset? start = null;
                    try { start = process.StartTime; } catch { }

                    var hasWindow = process.MainWindowHandle != IntPtr.Zero;
                    result.Add(new ProcessInfo(
                        process.Id,
                        process.ProcessName,
                        SafeWorkingSet(process),
                        start,
                        hasWindow,
                        hasWindow ? process.MainWindowTitle : null));
                }
                catch
                {
                    // 进程可能在枚举过程中退出。
                }
            }
        }

        return result;
    }

    private static long SafeWorkingSet(Process process)
    {
        try { return process.WorkingSet64; } catch { return 0; }
    }
}
