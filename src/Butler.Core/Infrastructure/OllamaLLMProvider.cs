using System.Net.Http.Json;
using Butler.Core.Abstractions;

namespace Butler.Core.Infrastructure;

/// <summary>本地 Ollama 实现，走原生 /api/generate 并强制 JSON 输出。</summary>
public sealed class OllamaLLMProvider : ILLMProvider
{
    private readonly HttpClient _http;
    private readonly string _model;

    public OllamaLLMProvider(HttpClient httpClient, string model = "qwen2.5:3b")
    {
        _http = httpClient;
        _model = model;
    }

    public static OllamaLLMProvider Create(
        string baseUrl = "http://localhost:11434",
        string model = "qwen2.5:3b")
    {
        var http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(5)
        };
        return new OllamaLLMProvider(http, model);
    }

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/generate");
        request.Content = JsonContent.Create(new
        {
            model = _model,
            prompt = systemPrompt + "\n\n" + userPrompt,
            stream = false,
            format = "json"
        });

        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var result = await response.Content.ReadFromJsonAsync<OllamaResponse>(cancellationToken: ct);
        return result?.Response;
    }
}

public sealed record OllamaResponse(string Response);
