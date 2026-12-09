namespace Butler.Windows.Services;

/// <summary>空闲/回来的状态边沿检测，只负责判断，具体动作由宿主执行。</summary>
public sealed class IdleWatcher
{
    private readonly TimeSpan _threshold;
    private readonly TimeSpan _resumeGrace;
    private bool _idle;

    public IdleWatcher(TimeSpan threshold, TimeSpan? resumeGrace = null)
    {
        _threshold = threshold;
        _resumeGrace = resumeGrace ?? TimeSpan.FromSeconds(5);
    }

    public bool IsIdle => _idle;

    public event Action<TimeSpan>? IdleEntered;
    public event Action<TimeSpan>? Resumed;

    /// <summary>传入当前空闲时长，返回本次是否发生状态切换。</summary>
    public bool Tick(TimeSpan idle)
    {
        if (!_idle && idle >= _threshold)
        {
            _idle = true;
            IdleEntered?.Invoke(idle);
            return true;
        }

        if (_idle && idle <= _resumeGrace)
        {
            _idle = false;
            Resumed?.Invoke(idle);
            return true;
        }

        return false;
    }
}
