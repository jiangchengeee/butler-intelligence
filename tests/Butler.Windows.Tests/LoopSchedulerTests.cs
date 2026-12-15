using System.Diagnostics;
using Butler.Windows.Infrastructure;
using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class LoopSchedulerTests
{
    private sealed class RecordingLog : IAppLog
    {
        public List<string> Errors { get; } = new();
        public List<string> Warnings { get; } = new();
        public event Action<string>? Written { add { } remove { } }

        public void Info(string message) { }
        public void Warn(string message) => Warnings.Add(message);
        public void Error(string message, Exception? exception = null) => Errors.Add(message);
    }

    [Fact]
    public async Task StopAsync_ReturnsEvenIfLoopIgnoresCancellation()
    {
        var scheduler = new LoopScheduler(NullAppLog.Instance);
        scheduler.Add("stubborn", _ => Task.Delay(Timeout.Infinite, CancellationToken.None));

        var watch = Stopwatch.StartNew();
        await scheduler.StopAsync(TimeSpan.FromMilliseconds(200));
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3),
            $"StopAsync 应按时返回，实际用了 {watch.Elapsed}");
    }

    [Fact]
    public async Task StopAsync_CancelsCooperativeLoops()
    {
        var scheduler = new LoopScheduler(NullAppLog.Instance);
        var stopped = false;
        scheduler.Add("cooperative", async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            stopped = true;
        });

        await scheduler.StopAsync(TimeSpan.FromSeconds(2));
        Assert.False(stopped);
    }

    [Fact]
    public async Task LoopException_IsLogged()
    {
        var log = new RecordingLog();
        var scheduler = new LoopScheduler(log);
        scheduler.Add("boom", _ => throw new InvalidOperationException("boom"));

        await scheduler.StopAsync(TimeSpan.FromSeconds(2));

        Assert.Contains(log.Errors, e => e.Contains("循环 boom"));
    }
}
