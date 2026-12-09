namespace Butler.Windows.Models;

/// <summary>电脑面板的一次采样。</summary>
public sealed record SystemSnapshot(
    DateTimeOffset At,
    double? VramUsedMb,
    double? VramTotalMb,
    double? CpuPercent,
    ulong RamUsedMb,
    ulong RamTotalMb,
    string? GpuName)
{
    public double? VramPercent =>
        VramUsedMb is not null && VramTotalMb is > 0
            ? VramUsedMb / VramTotalMb * 100
            : null;

    public double RamPercent =>
        RamTotalMb > 0 ? (double)RamUsedMb / RamTotalMb * 100 : 0;
}

public sealed record ChatMessage(DateTimeOffset At, bool IsUser, string Text);
