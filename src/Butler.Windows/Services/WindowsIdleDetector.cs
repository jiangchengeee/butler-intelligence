using System.Runtime.InteropServices;
using Butler.Core.Abstractions;
using Butler.Windows.Interop;

namespace Butler.Windows.Services;

/// <summary>用 GetLastInputInfo 计算用户空闲时长（键盘 / 鼠标最后一次输入至今）。</summary>
public sealed class WindowsIdleDetector : IIdleDetector
{
    public TimeSpan GetIdleDuration()
    {
        var info = new NativeMethods.LastInputInfo
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>()
        };

        if (!NativeMethods.GetLastInputInfo(ref info))
            return TimeSpan.Zero;

        var idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
        return TimeSpan.FromMilliseconds(idleMs);
    }
}
