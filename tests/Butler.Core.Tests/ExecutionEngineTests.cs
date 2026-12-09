using Butler.Core.Abstractions;
using Butler.Core.Engine;
using Butler.Core.Infrastructure;
using Butler.Core.Models;
using Xunit;

namespace Butler.Core.Tests;

public class ExecutionEngineTests
{
    [Fact]
    public void Execute_RunsAllActions_AndRecordsEvents()
    {
        var adapter = new RecordingAdapter();
        var store = new InMemoryEventStore();
        var engine = new ExecutionEngine(adapter, store);

        var state = new State("game", "游戏", "test",
            new[]
            {
                new ButlerAction("open_url", "https://example.com"),
                new ButlerAction("launch_app", "game.exe")
            });

        var count = engine.Execute(state);

        Assert.Equal(2, count);
        Assert.Equal(2, adapter.Executed.Count);
        Assert.Equal(2, store.GetAll().Count);
        Assert.All(store.GetAll(), e => Assert.Equal("game", e.StateId));
    }

    private sealed class RecordingAdapter : ISystemAdapter
    {
        public List<ButlerAction> Executed { get; } = new();

        public void Execute(ButlerAction action) => Executed.Add(action);
    }
}
