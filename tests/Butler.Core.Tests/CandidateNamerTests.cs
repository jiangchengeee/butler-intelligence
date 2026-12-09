using Butler.Core.Abstractions;
using Butler.Core.Infrastructure;
using Butler.Core.Models;
using Butler.Core.Services;
using Xunit;

namespace Butler.Core.Tests;

public class CandidateNamerTests
{
    [Fact]
    public async Task ParsesName_FromLLMJson()
    {
        var namer = new CandidateNamer(new StubLLM("{\"name\":\"打游戏\"}"));
        var candidate = Candidate("工作日");

        var name = await namer.NameAsync(candidate);

        Assert.Equal("打游戏", name);
    }

    [Fact]
    public async Task ReturnsNull_WhenLLMUnavailable()
    {
        var namer = new CandidateNamer(new NullLLMProvider());

        var name = await namer.NameAsync(Candidate("周末"));

        Assert.Null(name);
    }

    private static CandidateState Candidate(string dayKind) =>
        new("x", dayKind, "19:00", "Steam", "launch_app", 3, 3000, 0.7, 0.7,
            new[] { "launch_app", "launch_app" });

    private sealed class StubLLM : ILLMProvider
    {
        private readonly string _json;

        public StubLLM(string json) => _json = json;

        public Task<string?> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
            => Task.FromResult<string?>(_json);
    }
}
