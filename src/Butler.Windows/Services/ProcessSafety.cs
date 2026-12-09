using System.Runtime.InteropServices;
using Butler.Windows.Interop;

namespace Butler.Windows.Services;

/// <summary>
/// 进程安全边界：当前 Butler 的所有祖先进程（cmd / PowerShell / DSH / Explorer…）
/// 以及开发运行时（node / dotnet / python / java…）永远不参与“关闭建议”，更不会被自动关闭。
/// </summary>
public static class ProcessSafety
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessBasicInformationClass = 0;

    private static readonly Lazy<HashSet<int>> Ancestors = new(FindAncestors);

    public static IReadOnlySet<int> AncestorProcessIds => Ancestors.Value;

    public static bool IsAncestor(int processId) =>
        processId > 0 && Ancestors.Value.Contains(processId);

    private static HashSet<int> FindAncestors()
    {
        var result = new HashSet<int>();
        var current = Environment.ProcessId;

        // 防御性上限：正常进程树不会超过 32 层。
        for (var i = 0; i < 32; i++)
        {
            var parent = GetParentProcessId(current);
            if (parent <= 0 || parent == current || !result.Add(parent))
                break;
            current = parent;
        }

        return result;
    }

    private static int GetParentProcessId(int processId)
    {
        var handle = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
            return 0;

        try
        {
            var info = new NativeMethods.ProcessBasicInformation();
            var status = NativeMethods.NtQueryInformationProcess(
                handle,
                ProcessBasicInformationClass,
                ref info,
                Marshal.SizeOf<NativeMethods.ProcessBasicInformation>(),
                out _);

            return status == 0
                ? info.InheritedFromUniqueProcessId.ToInt32()
                : 0;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }
}
