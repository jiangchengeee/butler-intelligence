namespace Butler.Core.Abstractions;

/// <summary>LLM 提供者抽象。API（DeepSeek）与本地（Ollama）各自实现。</summary>
public interface ILLMProvider
{
    /// <summary>给定 system/user 提示，返回模型文本；失败或无法产出时返回 null。</summary>
    Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default);
}
