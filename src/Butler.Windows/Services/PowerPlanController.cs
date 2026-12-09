using System.Text.RegularExpressions;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services;

public static class PowerPlans
{
    public const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    public const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string PowerSaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";

    public static string? Resolve(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "balanced" or "均衡" => BalancedGuid,
        "high_performance" or "high" or "高性能" => HighPerformanceGuid,
        "power_saver" or "saver" or "节能" => PowerSaverGuid,
        _ => null
    };

    public static string NameOf(string? guid) => guid?.ToLowerInvariant() switch
    {
        BalancedGuid => "均衡",
        HighPerformanceGuid => "高性能",
        PowerSaverGuid => "节能",
        null => "未知",
        _ => guid
    };

    public static string? ParseActiveGuid(string output)
    {
        var match = Regex.Match(
            output ?? string.Empty,
            "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }
}

/// <summary>通过 powercfg 切换电源计划。</summary>
public sealed class PowerPlanController
{
    public string? GetActiveGuid()
    {
        var result = ProcessRunner.Run("powercfg", "/getactivescheme", TimeSpan.FromSeconds(5));
        return result.ExitCode == 0 ? PowerPlans.ParseActiveGuid(result.StdOut) : null;
    }

    public bool SetByName(string name)
    {
        var guid = PowerPlans.Resolve(name);
        return guid is not null && SetGuid(guid);
    }

    public bool SetGuid(string guid)
    {
        var result = ProcessRunner.Run("powercfg", $"/setactive {guid}", TimeSpan.FromSeconds(10));
        return result.ExitCode == 0;
    }
}
