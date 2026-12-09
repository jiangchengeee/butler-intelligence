namespace Butler.Core.Models;

/// <summary>一个行为状态，含默认操作序列。</summary>
public sealed record State(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<ButlerAction> Sequence);
