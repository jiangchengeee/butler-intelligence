using System.Net.Http.Json;
using Butler.Core.Abstractions;

namespace Butler.Core.Infrastructure;

/// <summary>本地 Ollama 实现，走原生 /api/generate 并强制 JSON 输出。</summary>
public sealed class OllamaLLMProvider : ILLMProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly string _keepAlive;

    public OllamaLLMProvider(HttpClient httpClient, string model = "qwen2.5:3b", string keepAlive = "5m")
    {
        _http = httpClient;
        _model = model;
        _keepAlive = keepAlive;
    }

    public static OllamaLLMProvider Create(
        string baseUrl = "http://localhost:11434",
        string model = "qwen2.5:3b",
        string keepAlive = "5m")
    {
        var http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(5)
        };
        return new OllamaLLMProvider(http, model, keepAlive);
    }

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/generate");
        request.Content = JsonContent.Create(new
        {
            model = _model,
            prompt = systemPrompt + "\n\n" + userPrompt,
            stream = false,
            format = "json",
            keep_alive = _keepAlive
        });

        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var result = await response.Content.ReadFromJsonAsync<OllamaResponse>(cancellationToken: ct);
        return result?.Response;
    }

    /// <summary>主动把模型从显存卸载，用于"游戏状态"等需要让出显存的场景。</summary>
    public async Task UnloadAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/generate");
        request.Content = JsonContent.Create(new
        {
            model = _model,
            prompt = "",
            stream = false,
            keep_alive = 0
        });

        using var _ = await _http.SendAsync(request, ct);
    }

    public void Dispose() => _http.Dispose();
}

public sealed record OllamaResponse(string Response);
