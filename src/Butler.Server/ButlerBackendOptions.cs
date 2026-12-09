namespace Butler.Server;

/// <summary>本地后端的可配置项，供 Butler.Api 与 Windows 客户端共用。</summary>
public sealed record ButlerBackendOptions(
    string DbPath = "butler.db",
    bool OllamaEnabled = true,
    string OllamaBaseUrl = "http://localhost:11434",
    string OllamaModel = "qwen2.5:3b",
    string OllamaKeepAlive = "5m",
    string? DeepSeekApiKey = null);
