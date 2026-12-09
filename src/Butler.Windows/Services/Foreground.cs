using System.Diagnostics;
using System.Text;
using Butler.Windows.Interop;

namespace Butler.Windows.Services;

public sealed record ForegroundInfo(
    string ProcessName,
    string WindowTitle,
    string? ExecutablePath = null,
    int ProcessId = 0)
{
    public static readonly ForegroundInfo Empty = new("未知程序", string.Empty);
}

public interface IForegroundWindowSource
{
    ForegroundInfo GetForeground();
}

/// <summary>Win32 前台窗口读取：进程名 + 窗口标题 + 可执行路径。</summary>
public sealed class Win32ForegroundWindowSource : IForegroundWindowSource
{
    public ForegroundInfo GetForeground()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return ForegroundInfo.Empty;

        var length = NativeMethods.GetWindowTextLength(hwnd);
        var title = new StringBuilder(Math.Max(length + 1, 256));
        NativeMethods.GetWindowText(hwnd, title, title.Capacity);

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return new ForegroundInfo("未知程序", title.ToString());

        try
        {
            using var process = Process.GetProcessById((int)pid);
            string? path = null;
            try { path = process.MainModule?.FileName; } catch { /* 权限不足时忽略 */ }

            var name = process.ProcessName;
            if (string.IsNullOrWhiteSpace(name))
                name = "未知程序";

            return new ForegroundInfo(name, title.ToString(), path, (int)pid);
        }
        catch
        {
            return new ForegroundInfo("未知程序", title.ToString(), null, (int)pid);
        }
    }
}

/// <summary>把连续的前台窗口切成带时长的 segment：程序变化或到达 flush 间隔时输出一段。</summary>
public sealed class WindowSegmentTracker
{
    private readonly TimeSpan _flushInterval;
    private ForegroundInfo? _current;
    private DateTimeOffset _since;
    private DateTimeOffset _lastFlush;

    public WindowSegmentTracker(TimeSpan? flushInterval = null)
        => _flushInterval = flushInterval ?? TimeSpan.FromMinutes(5);

    public ForegroundInfo? Current => _current;

    public WindowSegment? Tick(DateTimeOffset now, ForegroundInfo info)
    {
        if (_current is null)
        {
            _current = info;
            _since = now;
            _lastFlush = now;
            return null;
        }

        if (!SameApp(_current, info))
        {
            var segment = CreateSegment(now);
            _current = info;
            _since = now;
            _lastFlush = now;
            return segment;
        }

        if (now - _lastFlush >= _flushInterval && now > _since)
        {
            var segment = CreateSegment(now);
            _since = now;
            _lastFlush = now;
            return segment;
        }

        return null;
    }

    public void Reset()
    {
        _current = null;
    }

    public WindowSegment? Flush(DateTimeOffset now)
    {
        if (_current is null || now <= _since)
            return null;

        var segment = CreateSegment(now);
        _since = now;
        _lastFlush = now;
        return segment;
    }

    private WindowSegment CreateSegment(DateTimeOffset now) =>
        new(_current!, _since, now, now - _since);

    private static bool SameApp(ForegroundInfo a, ForegroundInfo b) =>
        string.Equals(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
}

public sealed record WindowSegment(
    ForegroundInfo Info,
    DateTimeOffset Start,
    DateTimeOffset End,
    TimeSpan Duration);
