using System.Net;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;

namespace GmmPanel.Tests;

// The limits that keep one visitor, or all of them, from making the panel and the game servers busy
[Collection(AloneCollection.Name)]
public sealed class LimitTests(PanelApp app) : IClassFixture<PanelApp>
{
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]   // The same one, as a dual-stack socket writes it
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff:ffff:ffff:ffff", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    [InlineData(null, "unknown")]
    public void AnIPv6AddressCountsWithItsWholeNetwork(string? address, string key) =>
        Assert.Equal(key, LimitKey.Of(address == null ? null : IPAddress.Parse(address)));

    private static async Task<int> Answered(PanelApp.Person person, string url, int times)
    {
        int answered = 0;
        for (int i = 0; i < times; i++)
            answered += (await person.GetAsync(url)).StatusCode == HttpStatusCode.TooManyRequests ? 0 : 1;
        return answered;
    }

    // 90 pages a minute for one address, however many of a network's addresses they come from; the server list's own refresh
    // is counted apart, so tabs left open at home don't lock anyone out
    [Fact]
    public async Task ANetworkSharesOneLimitAndTheListsRefreshHasItsOwn()
    {
        PanelApp.Person one = app.From("2001:db8:1:2::1"), two = app.From("2001:db8:1:2:aaaa::9"), other = app.From("2001:db8:1:3::1");
        Assert.Equal(120, await Answered(one, "/?handler=List", 120));
        Assert.Equal(50, await Answered(one, "/rules", 50));
        Assert.Equal(40, await Answered(two, "/rules", 50));
        Assert.Equal(0, await Answered(one, "/", 1));
        Assert.Equal(1, await Answered(one, "/?handler=List", 1));
        Assert.Equal(1, await Answered(other, "/", 1));
    }

    // Every search is a question to a game server's database: all visitors together get so many a minute from one server. What
    // everyone sees first, and the other servers, still answer
    [Fact]
    public async Task VisitorsSearchesAreCappedForEachServer()
    {
        var registry = new AgentRegistry();
        var server = new FakeServer(registry, "Production");
        var time = new FakeTime();
        server.Connection.Time = time;
        var data = new PublicData(registry);
        for (int i = 0; i < AgentConnection.VisitorsPerMinute; i++)
            Assert.True((await data.PublicAsync("simpleadmin", "bans", 1, $"word {i}", "all")).Ok);
        CommandResult refused = await data.PublicAsync("simpleadmin", "bans", 1, "one more", "all");
        Assert.Equal((false, AgentConnection.TooMany), (refused.Ok, refused.Message));
        Assert.Equal(AgentConnection.VisitorsPerMinute, server.Asked("query"));   // Not even sent

        Assert.True((await data.PublicAsync("simpleadmin", "bans", 1, "", "all")).Ok);
        Assert.True((await data.OwnAsync("simpleadmin", "bans", PanelApp.Player)).Ok);   // A player's own records
        Assert.True(new FakeServer(registry, "Surf").Connection.MayAskForVisitors());
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await data.PublicAsync("simpleadmin", "bans", 1, "one more", "all")).Ok);
    }
}
