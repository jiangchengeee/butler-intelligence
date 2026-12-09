using System.Net;
using System.Text;
using Butler.Core.Infrastructure;
using Xunit;

namespace Butler.Core.Tests;

public class OllamaLLMProviderTests
{
    [Fact]
    public async Task ParsesResponse_FromNativeApi()
    {
        const string body = "{\"response\":\"hello\"}";
        var handler = new FakeHandler(HttpStatusCode.OK, body);
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") };
        var provider = new OllamaLLMProvider(http, "qwen2.5:3b");

        var result = await provider.CompleteAsync("sys", "user");

        Assert.Equal("hello", result);
    }

    [Fact]
    public async Task ReturnsNull_WhenApiFails()
    {
        var handler = new FakeHandler(HttpStatusCode.InternalServerError, "{}");
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") };
        var provider = new OllamaLLMProvider(http, "qwen2.5:3b");

        var result = await provider.CompleteAsync("sys", "user");

        Assert.Null(result);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public FakeHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json")
            });
    }
}
