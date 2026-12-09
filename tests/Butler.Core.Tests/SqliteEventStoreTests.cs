using Butler.Core.Infrastructure;
using Butler.Core.Models;
using Xunit;

namespace Butler.Core.Tests;

public class SqliteEventStoreTests
{
    [Fact]
    public void Append_And_GetAll_RoundTrips()
    {
        using var store = new SqliteEventStore("Data Source=:memory:");
        var evt = new BehaviorEvent(DateTimeOffset.UtcNow, "game", "open_url", "https://example.com", "Chrome", 1234);

        store.Append(evt);

        var single = Assert.Single(store.GetAll());
        Assert.Equal("game", single.StateId);
        Assert.Equal("open_url", single.ActionType);
        Assert.Equal("https://example.com", single.Payload);
        Assert.Equal("Chrome", single.ForegroundApp);
        Assert.Equal(1234, single.DurationMs);
    }
}
