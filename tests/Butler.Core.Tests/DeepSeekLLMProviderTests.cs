using System.Net;
using System.Text;
using Butler.Core.Infrastructure;
using Xunit;

namespace Butler.Core.Tests;

public class DeepSeekLLMProviderTests
{
    [Fact]
    public async Task ReturnsContent_WhenApiSucceeds()
    {
        const string body = "{\"choices\":[{\"message\":{\"content\":\"hello\"}}]}";
        var handler = new FakeHandler(HttpStatusCode.OK, body);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.deepseek.com/") };
        var provider = new DeepSeekLLMProvider(http, "test-key");

        var result = await provider.CompleteAsync("sys", "user");

        Assert.Equal("hello", result);
    }

    [Fact]
    public async Task ReturnsNull_WhenApiFails()
    {
        var handler = new FakeHandler(HttpStatusCode.InternalServerError, "{}");
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.deepseek.com/") };
        var provider = new DeepSeekLLMProvider(http, "test-key");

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
