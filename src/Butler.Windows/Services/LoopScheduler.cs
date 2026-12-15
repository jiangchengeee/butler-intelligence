using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services;

/// <summary>统一管理后台循环：一个取消源，停机时一次性取消并等待全部退出。</summary>
public sealed class LoopScheduler : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _loops = new();
    private readonly IAppLog _log;

    public LoopScheduler(IAppLog log) => _log = log;

    public CancellationToken Token => _cts.Token;

    public void Add(string name, Func<CancellationToken, Task> loop)
    {
        _loops.Add(Task.Run(async () =>
        {
            try
            {
                await loop(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                // 正常停机。
            }
            catch (Exception ex)
            {
                _log.Error($"[循环 {name}] 异常退出", ex);
            }
        }, _cts.Token));
    }

    public async Task StopAsync(TimeSpan? timeout = null)
    {
        _cts.Cancel();
        try
        {
            var all = Task.WhenAll(_loops);
            if (timeout is null)
                await all;
            else
                await all.WaitAsync(timeout.Value);
        }
        catch (TimeoutException)
        {
            _log.Warn($"后台循环未在 {timeout} 内全部退出，继续停机。");
        }
        catch (OperationCanceledException)
        {
            // 正常取消。
        }
        catch (Exception ex)
        {
            _log.Warn($"停止后台循环时出现异常：{ex.Message}");
        }

        _loops.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts.Dispose();
    }
}
