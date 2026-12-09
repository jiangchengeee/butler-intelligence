using Butler.Core.Mining;
using Butler.Core.Models;
using Xunit;

namespace Butler.Core.Tests;

public class SessionSegmenterTests
{
    [Fact]
    public void KeepsCloseEvents_InOneSession()
    {
        var events = new[]
        {
            Ev(10, 0), Ev(10, 10), Ev(10, 20)
        };

        var sessions = new SessionSegmenter().Segment(events);

        Assert.Single(sessions);
        Assert.Equal(3, sessions[0].Events.Count);
    }

    [Fact]
    public void SplitsOnLongIdleGap()
    {
        var events = new[]
        {
            Ev(10, 0), Ev(10, 5), Ev(11, 0)
        };

        var sessions = new SessionSegmenter().Segment(events);

        Assert.Equal(2, sessions.Count);
        Assert.Equal(2, sessions[0].Events.Count);
        Assert.Single(sessions[1].Events);
    }

    private static BehaviorEvent Ev(int hour, int minute) =>
        new(new DateTimeOffset(2026, 12, 9, hour, minute, 0, TimeSpan.Zero),
            "game", "open_url", "x");
}
