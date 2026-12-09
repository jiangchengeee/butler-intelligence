using Butler.Core.Models;
using Butler.Core.Policy;

namespace Butler.Windows.Services;

public enum SystemActionKind
{
    OpenUrl,
    LaunchApp,
    CloseApp,
    RunScript,
    SetSystem,
    CleanCache,
    Power,
    Unknown
}

public sealed record SystemActionPlan(
    SystemActionKind Kind,
    string Target,
    string Arguments,
    RiskLevel Risk,
    IReadOnlyDictionary<string, string>? Settings = null);

/// <summary>把核心层的 ButlerAction 解析成可执行、可测试的计划；解析层不做任何系统调用。</summary>
public static class SystemActionPlanner
{
    public static SystemActionPlan Plan(ButlerAction action)
    {
        var type = (action.Type ?? string.Empty).Trim().ToLowerInvariant();
        var payload = (action.Payload ?? string.Empty).Trim();

        return type switch
        {
            "open_url" => new SystemActionPlan(
                SystemActionKind.OpenUrl, payload, string.Empty, RiskLevel.Low),

            "launch_app" => new SystemActionPlan(
                SystemActionKind.LaunchApp, payload, string.Empty, RiskLevel.Low),

            "close_app" => new SystemActionPlan(
                SystemActionKind.CloseApp, ToProcessName(payload), string.Empty, RiskLevel.Medium),

            "run_script" => new SystemActionPlan(
                SystemActionKind.RunScript, payload, string.Empty, RiskLevel.High),

            "clean_cache" => new SystemActionPlan(
                SystemActionKind.CleanCache, payload, string.Empty, RiskLevel.Medium),

            "set_system" => new SystemActionPlan(
                SystemActionKind.SetSystem, string.Empty, string.Empty, RiskLevel.Medium,
                ParseSettings(payload)),

            "shutdown" => PlanPower(payload),

            _ => new SystemActionPlan(
                SystemActionKind.Unknown, payload, string.Empty, RiskLevel.High)
        };
    }

    public static IReadOnlyDictionary<string, string> ParseSettings(string payload)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in (payload ?? string.Empty).Split(
                     new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index <= 0)
                continue;

            var key = pair[..index].Trim().ToLowerInvariant();
            var value = pair[(index + 1)..].Trim();
            if (key.Length > 0)
                result[key] = value;
        }

        return result;
    }

    public static string ToProcessName(string payload)
    {
        var text = (payload ?? string.Empty).Trim().Trim('"');
        if (text.Length == 0)
            return string.Empty;

        var file = Path.GetFileName(text);
        return ForegroundAppClassifier.Normalize(file);
    }

    private static SystemActionPlan PlanPower(string payload)
    {
        var parts = (payload ?? string.Empty)
            .Replace(':', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var verb = parts.Length > 0 ? parts[0].ToLowerInvariant() : "shutdown";
        // 默认给 60 秒缓冲；用户显式写 delay=0 才立即执行。
        var delay = 60;
        foreach (var setting in ParseSettings(string.Join(';', parts.Skip(1))))
        {
            if (setting.Key == "delay" && int.TryParse(setting.Value, out var seconds))
                delay = Math.Clamp(seconds, 0, 600);
        }

        return new SystemActionPlan(
            SystemActionKind.Power, verb, delay.ToString(), RiskLevel.High);
    }
}
