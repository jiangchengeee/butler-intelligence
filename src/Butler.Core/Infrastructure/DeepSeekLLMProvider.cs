using System.Net.Http.Headers;
using System.Net.Http.Json;
using Butler.Core.Abstractions;

namespace Butler.Core.Infrastructure;

/// <summary>DeepSeek 的 OpenAI 兼容实现。key 从环境变量读取，不写进代码。</summary>
public sealed class DeepSeekLLMProvider : ILLMProvider
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly string _model;

    public DeepSeekLLMProvider(HttpClient httpClient, string apiKey, string model = "deepseek-chat")
    {
        _http = httpClient;
        _apiKey = apiKey;
        _model = model;
    }

    public static DeepSeekLLMProvider Create(
        string apiKey,
        string baseUrl = "https://api.deepseek.com",
        string model = "deepseek-chat")
    {
        var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };
        return new DeepSeekLLMProvider(http, apiKey, model);
    }

    public async Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        request.Content = JsonContent.Create(new
        {
            model = _model,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            },
            temperature = 0,
            response_format = new { type = "json_object" }
        });

        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var chat = await response.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken: ct);
        return chat?.Choices?.FirstOrDefault()?.Message?.Content;
    }
}

public sealed record ChatResponse(List<Choice> Choices);
public sealed record Choice(ChatMessage Message);
public sealed record ChatMessage(string Content);
