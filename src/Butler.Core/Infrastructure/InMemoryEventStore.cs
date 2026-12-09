using Butler.Core.Abstractions;
using Butler.Core.Models;

namespace Butler.Core.Infrastructure;

public sealed class InMemoryEventStore : IEventStore
{
    private readonly List<BehaviorEvent> _events = new();

    public void Append(BehaviorEvent evt) => _events.Add(evt);

    public IReadOnlyList<BehaviorEvent> GetAll() => _events;
}
