namespace Butler.Core.Abstractions;

/// <summary>LLM 提供者抽象。API（DeepSeek）与本地（Ollama）各自实现。</summary>
public interface ILLMProvider
{
    /// <summary>把用户自然语言映射到候选状态 id；无法判断时返回 null。</summary>
    Task<string?> ClassifyIntentAsync(
        string userInput,
        IReadOnlyCollection<string> candidateStates,
        CancellationToken ct = default);
}
