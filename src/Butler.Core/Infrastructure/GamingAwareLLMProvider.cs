using Butler.Core.Abstractions;

namespace Butler.Core.Infrastructure;

/// <summary>游戏感知的 LLM 路由：打游戏时跳过本地模型、直连 API，并主动卸载本地模型让出显存。</summary>
public sealed class GamingAwareLLMProvider : ILLMProvider
{
    private readonly ILLMProvider _localChain;
    private readonly ILLMProvider _apiChain;
    private readonly OllamaLLMProvider? _ollama;
    private volatile bool _gaming;

    public GamingAwareLLMProvider(
        ILLMProvider localChain,
        ILLMProvider apiChain,
        OllamaLLMProvider? ollama = null)
    {
        _localChain = localChain;
        _apiChain = apiChain;
        _ollama = ollama;
    }

    public bool IsGaming
    {
        get => _gaming;
        set
        {
            _gaming = value;
            if (value && _ollama is not null)
            {
                _ = Task.Run(async () =>
                {
                    try { await _ollama.UnloadAsync(); }
                    catch { /* Ollama 未运行时忽略 */ }
                });
            }
        }
    }

    public Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
        => (_gaming ? _apiChain : _localChain).CompleteAsync(systemPrompt, userPrompt, ct);
}
