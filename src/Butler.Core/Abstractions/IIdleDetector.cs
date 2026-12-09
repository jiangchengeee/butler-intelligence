namespace Butler.Core.Abstractions;

/// <summary>检测用户空闲时长，用于自动降能耗 / 休眠。Windows 实现可用 GetLastInputInfo。</summary>
public interface IIdleDetector
{
    TimeSpan GetIdleDuration();
}
