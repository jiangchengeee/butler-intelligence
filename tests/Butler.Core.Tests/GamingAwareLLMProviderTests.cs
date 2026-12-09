using Butler.Core.Abstractions;
using Butler.Core.Infrastructure;
using Xunit;

namespace Butler.Core.Tests;

public class GamingAwareLLMProviderTests
{
    [Fact]
    public async Task RoutesToLocal_WhenNotGaming()
    {
        var provider = new GamingAwareLLMProvider(new Stub("local"), new Stub("api"));

        var result = await provider.CompleteAsync("s", "u");

        Assert.Equal("local", result);
    }

    [Fact]
    public async Task RoutesToApi_WhenGaming()
    {
        var provider = new GamingAwareLLMProvider(new Stub("local"), new Stub("api"))
        {
            IsGaming = true
        };

        var result = await provider.CompleteAsync("s", "u");

        Assert.Equal("api", result);
    }

    private sealed class Stub : ILLMProvider
    {
        private readonly string _result;

        public Stub(string result) => _result = result;

        public Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
            => Task.FromResult<string?>(_result);
    }
}
