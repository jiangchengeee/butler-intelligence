using System.Text.Json;

namespace Butler.Windows.Services.Vpn;

public sealed record FlClashConfig(
    bool VpnEnabled,
    bool SystemProxy,
    bool Tun,
    int MixedPort,
    string? ExternalController,
    string? Secret)
{
    public string ProxyServer => $"127.0.0.1:{MixedPort}";
    public bool HasExternalController => !string.IsNullOrWhiteSpace(ExternalController);
}

/// <summary>
/// FlClash 的实际状态在 %APPDATA%\com.follow\clash 下：
/// shared_preferences.json 里的 flutter.config 是 UI 设置，config.yaml 是最终给 mihomo 的配置。
/// </summary>
public static class FlClashConfigReader
{
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "com.follow", "clash");

    public static string DefaultPreferencesPath => Path.Combine(DefaultDirectory, "shared_preferences.json");

    public static string DefaultYamlPath => Path.Combine(DefaultDirectory, "config.yaml");

    public static FlClashConfig? Read(string? preferencesPath = null, string? yamlPath = null)
    {
        var prefsPath = preferencesPath ?? DefaultPreferencesPath;
        var configPath = yamlPath ?? DefaultYamlPath;

        var prefsJson = TryRead(prefsPath);
        var yaml = TryRead(configPath);
        if (prefsJson is null && yaml is null)
            return null;

        return Parse(prefsJson, yaml);
    }

    public static FlClashConfig? Parse(string? preferencesJson, string? yaml = null)
    {
        if (string.IsNullOrWhiteSpace(preferencesJson) && string.IsNullOrWhiteSpace(yaml))
            return null;

        var systemProxy = false;
        var tun = false;
        var vpnEnabled = false;
        var mixedPort = 7890;
        string? externalController = null;
        string? secret = null;

        if (!string.IsNullOrWhiteSpace(preferencesJson))
        {
            try
            {
                using var outer = JsonDocument.Parse(preferencesJson);
                if (outer.RootElement.TryGetProperty("flutter.config", out var innerProperty)
                    && innerProperty.GetString() is { Length: > 0 } innerJson)
                {
                    using var inner = JsonDocument.Parse(innerJson);
                    var root = inner.RootElement;

                    var patch = Property(root, "patchClashConfig");
                    var network = Property(root, "networkProps");
                    var vpn = Property(root, "vpnProps");

                    systemProxy = Bool(network, "systemProxy");
                    vpnEnabled = Bool(vpn, "enable");
                    tun = Bool(Property(patch, "tun"), "enable");
                    mixedPort = Int(patch, "mixed-port") ?? mixedPort;
                    externalController = Text(patch, "external-controller");
                }
            }
            catch
            {
                // 配置在 FlClash 写入过程中可能短暂不是合法 JSON，退回 yaml。
            }
        }

        if (!string.IsNullOrWhiteSpace(yaml))
        {
            var parsed = ParseYaml(yaml);
            if (parsed.ExternalController is not null)
                externalController = parsed.ExternalController;
            if (parsed.Secret is not null)
                secret = parsed.Secret;
            if (parsed.MixedPort is > 0)
                mixedPort = parsed.MixedPort.Value;
        }

        if (mixedPort <= 0)
            mixedPort = 7890;

        return new FlClashConfig(
            vpnEnabled,
            systemProxy,
            tun,
            mixedPort,
            NormalizeController(externalController),
            secret);
    }

    private static (string? ExternalController, string? Secret, int? MixedPort) ParseYaml(string yaml)
    {
        string? external = null;
        string? secret = null;
        int? port = null;

        foreach (var rawLine in yaml.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("external-controller:", StringComparison.OrdinalIgnoreCase))
                external = CleanValue(line["external-controller:".Length..]);
            else if (line.StartsWith("secret:", StringComparison.OrdinalIgnoreCase))
                secret = CleanValue(line["secret:".Length..]);
            else if (line.StartsWith("mixed-port:", StringComparison.OrdinalIgnoreCase)
                     && int.TryParse(CleanValue(line["mixed-port:".Length..]), out var value))
                port = value;
        }

        return (external, secret, port);
    }

    private static string? NormalizeController(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var url = value.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url;

        return url.TrimEnd('/');
    }

    private static string? CleanValue(string? value)
    {
        var cleaned = (value ?? string.Empty).Trim().Trim('"', '\'');
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private static string? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
            ? value
            : default;

    private static bool Bool(JsonElement element, string name) =>
        Property(element, name).ValueKind == JsonValueKind.True;

    private static int? Int(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value
        && value.TryGetInt32(out var number)
            ? number
            : null;

    private static string? Text(JsonElement element, string name) =>
        Property(element, name).ValueKind == JsonValueKind.String
            ? CleanValue(Property(element, name).GetString())
            : null;
}
