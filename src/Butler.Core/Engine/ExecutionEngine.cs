using Butler.Core.Abstractions;
using Butler.Core.Models;

namespace Butler.Core.Engine;

/// <summary>执行引擎：按序执行一个状态的操作序列，并记录行为事件。</summary>
public sealed class ExecutionEngine
{
    private readonly ISystemAdapter _adapter;
    private readonly IEventStore _store;

    public ExecutionEngine(ISystemAdapter adapter, IEventStore store)
    {
        _adapter = adapter;
        _store = store;
    }

    public int Execute(State state)
    {
        var executed = 0;
        foreach (var action in state.Sequence)
        {
            _adapter.Execute(action);
            _store.Append(new BehaviorEvent(DateTimeOffset.UtcNow, state.Id, action.Type, action.Payload));
            executed++;
        }
        return executed;
    }
}
