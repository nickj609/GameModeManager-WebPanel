using System.Net;
using GmmPanel.Agents;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging;

namespace GmmPanel.Tests;

// What one visitor may ask the game servers, beside what all of them may: made-up profiles and searches from one address
// leave the others theirs
[Collection(AloneCollection.Name)]
public sealed class VisitorShareTests(PanelApp app) : IClassFixture<PanelApp>
{
    private const string Known = "76561198000000201";   // By K4-System, not by the panel

    // The names of the lists the players' rows were asked from
    private static ResultMessage K4(CommandMessage command) => command.Args.GetValueOrDefault("list") == "player" && command.Args.GetValueOrDefault("search") == Known
        ? FakeServer.Rows(new Dictionary<string, string?> { ["steamid"] = Known, ["name"] = "Kay", ["place"] = "4", ["rank"] = "Gold", ["points"] = "1200" })
        : FakeServer.Rows();

    private const string Status = """
        {"players":1,"maxPlayers":10,"map":{"name":"de_dust2"},"roster":[],"data":[
          {"id":"k4system","name":"K4-System","available":true,"database":"0A1B2C3D4E5F","lists":[
            {"id":"ranks","label":"Ranks","search":true},{"id":"player","label":"Rank","search":true},{"id":"stats","label":"Stats","search":true},
            {"id":"completed","label":"Completed missions","search":true},{"id":"achievements","label":"Achievements","search":true}]}]}
        """;

    [Fact]
    public async Task MadeUpProfilesCostOneQuestionEachAndLeaveTheOthersTheirs()
    {
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Status);
        app.Alpha.Answers = K4;
        PanelApp.Person visitor = app.From("203.0.113.21");
        int before = app.Alpha.Asked("query");
        for (int i = 0; i < 85; i++)   // Under the 90 pages a minute that an address gets
            Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/u/{76561198100000000 + i}")).StatusCode);
        Assert.Equal(85, app.Alpha.Asked("query") - before);

        // Someone else still gets the player's rank and all that's asked once it's there
        before = app.Alpha.Asked("query");
        HttpResponseMessage profile = await app.From("203.0.113.22").GetAsync("/u/" + Known);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.Contains("Kay", await profile.Content.ReadAsStringAsync());
        Assert.InRange(app.Alpha.Asked("query") - before, 4, 8);
    }

    [Fact]
    public async Task AnAddressGetsItsShareAndTheOthersTheRest()
    {
        var registry = new AgentRegistry();
        var server = new FakeServer(registry, "Production");
        var time = new FakeTime();
        (server.Connection.Visitors.Time, registry.Shares.Time) = (time, time);
        var data = new PublicData(registry);
        Task<CommandResult> SearchAsync(string word) => data.PublicAsync("simpleadmin", "bans", 1, word, "all");

        Visitor.Address = "203.0.113.7";
        for (int i = 0; i < AgentRegistry.SharePerMinute; i++)
            Assert.True((await SearchAsync($"word {i}")).Ok);
        Assert.Equal((false, AgentConnection.TooMany), (await SearchAsync("one more") is var refused ? refused.Ok : true, refused.Message));
        Assert.True((await SearchAsync("word 1")).Ok);                                  // Kept: no question
        Assert.True((await data.PublicAsync("simpleadmin", "bans", 1, "", "all")).Ok);   // The same for everyone
        Visitor.Address = "203.0.113.8";
        Assert.True((await SearchAsync("one more")).Ok);

        // The panel's own (the bell) is no visitor's
        Visitor.Address = null;
        for (int i = 0; i < AgentConnection.VisitorsPerMinute + 10; i++)
            Assert.True((await SearchAsync($"its own {i}")).Ok);

        Visitor.Address = "203.0.113.7";
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await SearchAsync("a minute later")).Ok);
        Assert.True(AgentRegistry.SharePerMinute * 2 < AgentConnection.VisitorsPerMinute);
    }

    [Fact]
    public void TheLogSaysOnceAMinuteThatVisitorsHaveToWait()
    {
        var log = new Lines();
        var registry = new AgentRegistry(null, log);
        var server = new FakeServer(registry, "Production");
        var time = new FakeTime();
        server.Connection.Visitors.Time = time;
        Visitor.Address = "203.0.113.7";
        for (int minute = 1; minute <= 2; minute++)
        {
            for (int i = 0; i < AgentConnection.VisitorsPerMinute; i++)
                Assert.True(registry.TakeVisitor(server.Connection));
            for (int i = 0; i < 50; i++)
                Assert.False(registry.TakeVisitor(server.Connection));
            Assert.Equal(minute, log.Written.Count);
            time.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.Contains("Production", log.Written[0]);
    }

    private sealed class Lines : ILogger<AgentRegistry>
    {
        public List<string> Written { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Written.Add(formatter(state, exception));
    }
}
