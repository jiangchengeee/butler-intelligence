using Butler.Core.Abstractions;
using Butler.Core.Infrastructure;
using Xunit;

namespace Butler.Core.Tests;

public class FallbackLLMProviderTests
{
    [Fact]
    public async Task UsesFirstProviderThatReturns()
    {
        var fallback = new FallbackLLMProvider(new Stub(null), new Stub("second"));

        var result = await fallback.CompleteAsync("s", "u");

        Assert.Equal("second", result);
    }

    [Fact]
    public async Task ReturnsNull_WhenAllFail()
    {
        var fallback = new FallbackLLMProvider(new Stub(null), new Stub(null));

        var result = await fallback.CompleteAsync("s", "u");

        Assert.Null(result);
    }

    private sealed class Stub : ILLMProvider
    {
        private readonly string? _result;

        public Stub(string? result) => _result = result;

        public Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
            => Task.FromResult(_result);
    }
}
