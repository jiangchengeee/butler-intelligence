namespace Butler.Core.Models;

/// <summary>意图识别结果。Source：llm / rule。</summary>
public sealed record IntentResult(string StateId, string Source);
