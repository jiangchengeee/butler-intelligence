using Butler.Core.Abstractions;
using Butler.Core.Infrastructure;
using Butler.Core.Models;
using Butler.Core.Services;
using Xunit;

namespace Butler.Core.Tests;

public class IntentServiceTests
{
    private static readonly State Game = new("game", "游戏", "打开游戏", Array.Empty<ButlerAction>());
    private static readonly State Study = new("study", "学习", "专注学习", Array.Empty<ButlerAction>());

    [Fact]
    public async Task FallsBackToRules_WhenLLMReturnsNull()
    {
        var service = new IntentService(new NullLLMProvider());

        var result = await service.ResolveAsync("我想打游戏放松一下", new[] { Game, Study });

        Assert.NotNull(result);
        Assert.Equal("game", result!.StateId);
        Assert.Equal("rule", result.Source);
    }

    [Fact]
    public async Task UsesLLM_WhenLLMReturnsValidState()
    {
        var service = new IntentService(new StubLLM("study"));

        var result = await service.ResolveAsync("帮我进入专注模式", new[] { Game, Study });

        Assert.NotNull(result);
        Assert.Equal("study", result!.StateId);
        Assert.Equal("llm", result.Source);
    }

    [Fact]
    public async Task ReturnsNull_WhenUnrecognized()
    {
        var service = new IntentService(new NullLLMProvider());

        var result = await service.ResolveAsync("随便干点啥", new[] { Game, Study });

        Assert.Null(result);
    }

    private sealed class StubLLM : ILLMProvider
    {
        private readonly string _id;

        public StubLLM(string id) => _id = id;

        public Task<string?> ClassifyIntentAsync(
            string userInput,
            IReadOnlyCollection<string> candidateStates,
            CancellationToken ct = default)
            => Task.FromResult<string?>(_id);
    }
}
