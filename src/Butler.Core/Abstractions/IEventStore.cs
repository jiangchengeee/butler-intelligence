using Butler.Core.Models;

namespace Butler.Core.Abstractions;

/// <summary>行为事件存储。Phase 1 用内存实现，后续换成 SQLite。</summary>
public interface IEventStore
{
    void Append(BehaviorEvent evt);
    IReadOnlyList<BehaviorEvent> GetAll();
}
