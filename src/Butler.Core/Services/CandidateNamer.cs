using System.Text.Json;
using Butler.Core.Abstractions;
using Butler.Core.Models;

namespace Butler.Core.Services;

/// <summary>给候选状态起自然名，失败返回 null 由调用方用规则名兜底。</summary>
public sealed class CandidateNamer
{
    private readonly ILLMProvider _llm;

    public CandidateNamer(ILLMProvider llm) => _llm = llm;

    public async Task<string?> NameAsync(CandidateState candidate, CancellationToken ct = default)
    {
        const string system =
            "你是行为命名助手。根据候选状态信息，给一个 2-6 个字的自然状态名。" +
            "只输出 JSON：{\"name\":\"...\"}。";
        var user =
            $"时段：{candidate.TimeSlot}；前台程序：{candidate.ForegroundApp}；" +
            $"高频动作：{candidate.TopAction}；典型序列：{string.Join(" → ", candidate.TypicalSequence)}";

        var content = await _llm.CompleteAsync(system, user, ct);
        if (string.IsNullOrWhiteSpace(content))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(content);
            var name = doc.RootElement.GetProperty("name").GetString();
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch
        {
            return null;
        }
    }
}
