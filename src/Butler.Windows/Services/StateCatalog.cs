using Butler.Core.Models;
using Butler.Windows.Infrastructure;
using Butler.Windows.Models;

namespace Butler.Windows.Services;

/// <summary>状态目录：内置状态 + 用户/AI 添加的状态，当前状态持久化到 settings.json。</summary>
public sealed class StateCatalog
{
    private readonly object _gate = new();
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly List<StateDefinition> _states;

    public StateCatalog(AppSettings settings, SettingsStore store)
    {
        _settings = settings;
        _store = store;

        _states = new List<StateDefinition>();
        foreach (var state in AppSettings.BuiltInStates.Concat(settings.CustomStates))
        {
            if (_states.All(s => !string.Equals(s.Id, state.Id, StringComparison.OrdinalIgnoreCase)))
                _states.Add(state);
        }

        if (_states.All(s => s.Id != settings.CurrentStateId))
            settings.CurrentStateId = _states[0].Id;
    }

    public IReadOnlyList<StateDefinition> States
    {
        get { lock (_gate) return _states.ToList(); }
    }

    public string CurrentId
    {
        get { lock (_gate) return _settings.CurrentStateId; }
    }

    public StateDefinition Current
    {
        get
        {
            lock (_gate)
            {
                return _states.FirstOrDefault(s => s.Id == _settings.CurrentStateId) ?? _states[0];
            }
        }
    }

    public event Action? Changed;

    public StateDefinition SwitchTo(string id)
    {
        StateDefinition state;
        lock (_gate)
        {
            state = _states.FirstOrDefault(s => s.Id == id)
                ?? throw new KeyNotFoundException($"未知状态：{id}");
            _settings.CurrentStateId = state.Id;
            _store.Save(_settings);
        }

        Changed?.Invoke();
        return state;
    }

    public bool AddCustom(StateDefinition state)
    {
        lock (_gate)
        {
            if (_states.Any(s => string.Equals(s.Id, state.Id, StringComparison.OrdinalIgnoreCase)))
                return false;

            _states.Add(state);
            _settings.CustomStates.Add(state);
            _store.Save(_settings);
        }

        Changed?.Invoke();
        return true;
    }

    public State ToCore(StateDefinition definition) =>
        new(definition.Id, definition.Name, definition.Description, definition.Sequence);

    public static string NewCustomId() => "custom-" + Guid.NewGuid().ToString("N")[..8];
}
