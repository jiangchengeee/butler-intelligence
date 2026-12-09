using Butler.Core.Engine;
using Butler.Core.Models;
using Xunit;

namespace Butler.Core.Tests;

public class StateMachineTests
{
    private static State MakeState(string id = "game") =>
        new(id, id, "test", Array.Empty<ButlerAction>());

    [Fact]
    public void SwitchTo_UpdatesCurrentState()
    {
        var machine = new StateMachine();
        machine.Register(MakeState("game"));

        var state = machine.SwitchTo("game");

        Assert.Equal("game", state.Id);
        Assert.Equal("game", machine.CurrentStateId);
    }

    [Fact]
    public void SwitchTo_UnknownState_Throws()
    {
        var machine = new StateMachine();

        Assert.Throws<KeyNotFoundException>(() => machine.SwitchTo("nope"));
    }
}
