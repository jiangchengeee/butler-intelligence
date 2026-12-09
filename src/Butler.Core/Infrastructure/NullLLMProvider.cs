using Butler.Core.Abstractions;

namespace Butler.Core.Infrastructure;

/// <summary>始终返回 null 的 LLM 实现，用于测试规则回退；DeepSeek 实现后续接入。</summary>
public sealed class NullLLMProvider : ILLMProvider
{
    public Task<string?> ClassifyIntentAsync(
        string userInput,
        IReadOnlyCollection<string> candidateStates,
        CancellationToken ct = default)
        => Task.FromResult<string?>(null);
}
