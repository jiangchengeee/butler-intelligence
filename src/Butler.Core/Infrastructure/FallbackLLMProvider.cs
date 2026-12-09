using Butler.Core.Abstractions;

namespace Butler.Core.Infrastructure;

/// <summary>按顺序尝试多个 LLM 提供者，首个返回非空结果的胜出。</summary>
public sealed class FallbackLLMProvider : ILLMProvider
{
    private readonly IReadOnlyList<ILLMProvider> _providers;

    public FallbackLLMProvider(params ILLMProvider[] providers) => _providers = providers;

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        foreach (var provider in _providers)
        {
            try
            {
                var result = await provider.CompleteAsync(systemPrompt, userPrompt, ct);
                if (result is not null)
                    return result;
            }
            catch
            {
                // 尝试下一个提供者
            }
        }

        return null;
    }
}
