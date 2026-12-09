using Butler.Core.Abstractions;

namespace Butler.Core.Infrastructure;

/// <summary>始终返回 null 的 LLM 实现，用于规则回退与离线场景。</summary>
public sealed class NullLLMProvider : ILLMProvider
{
    public Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
        => Task.FromResult<string?>(null);
}
