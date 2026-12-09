using Butler.Core.Models;

namespace Butler.Core.Engine;

/// <summary>状态机：维护状态集合与当前状态。</summary>
public sealed class StateMachine
{
    private readonly Dictionary<string, State> _states = new();

    public string? CurrentStateId { get; private set; }
    public IReadOnlyCollection<State> States => _states.Values;

    public void Register(State state) => _states[state.Id] = state;

    public State SwitchTo(string stateId)
    {
        if (!_states.TryGetValue(stateId, out var state))
            throw new KeyNotFoundException($"未知状态: {stateId}");
        CurrentStateId = stateId;
        return state;
    }
}
