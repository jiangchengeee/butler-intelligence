using System.Text.Json;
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

        var llmId = await TryLLMAsync(input, ids, ct);
        if (llmId is not null && states.Any(s => s.Id == llmId))
            return new IntentResult(llmId, "llm");

        var rule = states.FirstOrDefault(s =>
            input.Contains(s.Name, StringComparison.OrdinalIgnoreCase));

        return rule is null ? null : new IntentResult(rule.Id, "rule");
    }

    private async Task<string?> TryLLMAsync(string input, IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        const string system =
            "你是意图识别助手。根据用户的话，从候选状态 id 中选择最匹配的一个。" +
            "只输出 JSON：{\"stateId\":\"...\"}；无法判断时输出 {\"stateId\":null}。" +
            "注意：用户只是在提问、请教知识或闲聊（例如问某个语言的特性、问时间），并不是想切换状态，" +
            "必须输出 {\"stateId\":null}。只有明确表达想进入某个状态时才给出状态 id。";
        var user = $"候选状态 id：{string.Join("、", ids)}\n用户说：{input}";

        var content = await _llm.CompleteAsync(system, user, ct);
        if (string.IsNullOrWhiteSpace(content))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(content);
            return doc.RootElement.GetProperty("stateId").GetString();
        }
        catch
        {
            return null;
        }
    }
}
