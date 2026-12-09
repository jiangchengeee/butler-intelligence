using Butler.Core.Abstractions;
using Butler.Core.Models;

namespace Butler.Core.Services;

/// <summary>意图识别：先试 LLM，失败回退到规则匹配。</summary>
public sealed class IntentService
{
    private readonly ILLMProvider _llm;

    public IntentService(ILLMProvider llm) => _llm = llm;

    public async Task<IntentResult?> ResolveAsync(
        string input,
        IReadOnlyCollection<State> states,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        var ids = states.Select(s => s.Id).ToList();

        var llmId = await _llm.ClassifyIntentAsync(input, ids, ct);
        if (llmId is not null && states.Any(s => s.Id == llmId))
            return new IntentResult(llmId, "llm");

        var rule = states.FirstOrDefault(s =>
            input.Contains(s.Name, StringComparison.OrdinalIgnoreCase));

        return rule is null ? null : new IntentResult(rule.Id, "rule");
    }
}
