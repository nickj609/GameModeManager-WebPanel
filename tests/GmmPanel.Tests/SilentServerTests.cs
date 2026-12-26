using System.Diagnostics;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// What the panel does when a game server is away, hung or slow: a page waits a moment at most, one question that got no
// answer keeps the next from waiting too, and what a server couldn't say is never taken for news
[Collection(AloneCollection.Name)]   // It shortens AgentConnection's waits, which every test shares
public sealed class SilentServerTests : IDisposable
{
    private const string Player = "76561198000000003";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly List<History> _histories = new();
    private readonly FakeTime _time = new();
    private readonly (TimeSpan Answer, TimeSpan Quiet) _waits = (AgentConnection.AnswerWait, AgentConnection.QuietFor);

    public SilentServerTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), """{"servers":[{"name":"Production"}],"integrations":{"feature:vip":true}}""");
    }

    public void Dispose()
    {
        (AgentConnection.AnswerWait, AgentConnection.QuietFor) = _waits;
        foreach (History history in _histories)
            history.Dispose();
        TestFolder.Delete(_dir);
    }

    private static CommandResult Ask(FakeServer server, string name = "query") =>
        server.Connection.RunAsync(name, new() { ["source"] = "simpleadmin", ["list"] = "bans" }, "", "Test").GetAwaiter().GetResult();

    // ---------- One hung server ----------

    [Fact]
    public void AfterAnUnansweredQuestionTheNextOnesDontWait()
    {
        AgentConnection.AnswerWait = TimeSpan.FromMilliseconds(200);
        var server = new FakeServer(new AgentRegistry(), "Production") { Hung = true };
        Assert.False(Ask(server).Ok);
        Assert.True(server.Connection.Quiet);

        var clock = Stopwatch.StartNew();
        CommandResult next = Ask(server);
        Assert.False(next.Ok);
        Assert.Equal("The server isn't answering. Try again in a moment.", next.Message);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 150);
        Assert.Equal(1, server.Asked("query"));   // Not even sent
    }

    // A page can take the link a moment before it closes: whatever the socket then says, it's a refusal, not an error page
    [Fact]
    public void ACommandOnALinkThatJustClosedSaysSo()
    {
        foreach (Exception closed in new Exception[] { new InvalidOperationException(), new ObjectDisposedException("socket"), new System.Net.WebSockets.WebSocketException() })
        {
            var server = new FakeServer(new AgentRegistry(), "Production") { Broken = closed };
            Assert.Equal((false, "The link to the server dropped before the command was sent."), (Ask(server, "change_map").Ok, Ask(server, "change_map").Message));
        }
    }

    // A person's own command always goes out, and any answer means the server is back
    [Fact]
    public void ACommandIsStillSentAndAnAnswerEndsTheQuiet()
    {
        AgentConnection.AnswerWait = TimeSpan.FromMilliseconds(200);
        var server = new FakeServer(new AgentRegistry(), "Production") { Hung = true };
        Ask(server);
        server.Hung = false;
        Assert.True(Ask(server, "moderate").Ok);
        Assert.False(server.Connection.Quiet);
        Assert.True(Ask(server).Ok);
    }

    [Fact]
    public async Task ThePageGoesOnWithoutALateAnswer()
    {
        var never = new TaskCompletionSource<string?>();
        var clock = Stopwatch.StartNew();
        Assert.Null(await never.Task.Within(Task.Delay(100)));
        Assert.InRange(clock.ElapsedMilliseconds, 50, 3000);
        Assert.Equal("here", await Task.FromResult<string?>("here").Within(Task.CompletedTask));   // In time, whatever the limit says
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.FromException<string?>(new InvalidOperationException()).Within(Task.Delay(1000)));
    }

    [Fact]
    public async Task TheSameQuestionGoesOutOnce()
    {
        var asking = new Asking<int>();
        var answer = new TaskCompletionSource<int>();
        int asked = 0;
        Task<int> Ask() => asking.Ask("rank", () => { asked++; return answer.Task; });
        Task<int> first = Ask(), second = Ask();
        answer.SetResult(7);
        Assert.Equal((7, 7), (await first, await second));
        Assert.Equal(1, asked);
        Assert.Equal(7, await Ask());   // Asked again later: nothing is kept
        Assert.Equal(2, asked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => asking.Ask("rank", () => throw new InvalidOperationException()));
        Assert.Equal(7, await Ask());
    }

    // An answer that came after the page gave up is there when the page is opened again, for a while; a quick or a bad one isn't
    [Fact]
    public async Task ALateAnswerIsKeptForTheNextOpening()
    {
        var asking = new Asking<int>(found => found > 0, _time);
        int asked = 0;
        async Task<int> AskAsync(int found, int seconds)
        {
            var answer = new TaskCompletionSource<int>();
            Task<int> given = asking.Ask("store", () => { asked++; return answer.Task; });
            _time.Advance(TimeSpan.FromSeconds(seconds));
            answer.TrySetResult(found);
            return await given;
        }

        Assert.Equal(1, await AskAsync(1, 4));
        Assert.Equal(1, await AskAsync(2, 10));   // The one kept, 10 seconds on
        Assert.Equal(1, asked);
        _time.Advance(TimeSpan.FromSeconds(6));
        await Task.Delay(100);
        Assert.Equal(3, await AskAsync(3, 1));    // Let go by now; and this one came in time, so it isn't kept
        Assert.Equal(0, await AskAsync(0, 4));    // Nor a refusal, however late
        Assert.Equal(4, await AskAsync(4, 4));
        Assert.Equal(4, asked);
        asking.Forget("store");                   // Something was bought since
        Assert.Equal(5, await AskAsync(5, 0));
    }

    // ---------- The bell ----------

    private Notices Bell(AgentRegistry registry)
    {
        var store = new PanelStore(_dir);
        var history = new History(store, NullLogger<History>.Instance);
        _histories.Add(history);
        return new Notices(store, new PublicData(registry), new Tickets(store, NullLogger<Tickets>.Instance), new Vips(registry, store), new Ranks(registry, store, new UserPrefs(store, NullLogger<UserPrefs>.Instance)),
            new Stores(registry, history), NullLogger<Notices>.Instance, _time);
    }

    // The panel started again, and the bell looks once its next read is due
    private async Task<List<Notices.Notice>> Look(AgentRegistry registry)
    {
        _time.Advance(TimeSpan.FromMinutes(11));
        Notices bell = Bell(registry);
        await bell.CheckQuickAsync(PanelUser.ForTask(Player, "Player", new PanelStore(_dir)), null);
        return bell.For(Player);
    }

    private static Dictionary<string, string?> Ban(string reason, string status = "EXPIRED") =>
        new() { ["steamid"] = Player, ["created"] = "2024-03-01 12:00", ["reason"] = reason, ["length"] = "1 day", ["status"] = status };

    private readonly List<Dictionary<string, string?>> _bans = new() { Ban("old one"), Ban("old two") };
    private Dictionary<string, string?>? _vip;

    private ResultMessage Answer(CommandMessage command) => command.Args.GetValueOrDefault("list") switch
    {
        "bans" => FakeServer.Rows(_bans.ToArray()),
        "vips" when _vip != null => FakeServer.Rows(_vip),
        _ => FakeServer.Rows()
    };

    [Fact]
    public async Task OldBansArentNewsAfterALookWithNoServer()
    {
        var up = new AgentRegistry();
        _ = new FakeServer(up, "Production", Answer);
        Assert.Empty(await Look(up));
        Assert.Empty(await Look(new AgentRegistry()));   // Looked at before the server was back
        Assert.Empty(await Look(up));

        _bans.Add(Ban("a new one", "ACTIVE"));
        Assert.Equal("1 day: a new one", Assert.Single(await Look(up)).Value);
        _bans[2] = Ban("a new one", "EXPIRED");
        Assert.Equal(new[] { "ended", "ban" }, (await Look(up)).Select(n => n.Kind));
    }

    // Someone whose very first look finds the servers off: their records and VIP are noted at the first one that's answered
    [Fact]
    public async Task AFirstLookWithNoServerMakesNoNewsLater()
    {
        _vip = new() { ["steamid"] = Player, ["group"] = "Gold", ["ends.at"] = "" };
        Assert.Empty(await Look(new AgentRegistry()));
        var up = new AgentRegistry();
        _ = new FakeServer(up, "Production", Answer);
        Assert.Empty(await Look(up));
        _vip = new() { ["steamid"] = Player, ["group"] = "Diamond", ["ends.at"] = "" };
        Assert.Equal("Diamond", Assert.Single(await Look(up)).Value);
    }

    // A server that's connected but refuses or fails says nothing either
    [Fact]
    public async Task AFailedReadIsntNews()
    {
        var up = new AgentRegistry();
        var server = new FakeServer(up, "Production", Answer);
        Assert.Empty(await Look(up));
        server.Answers = _ => new ResultMessage { Ok = false, Message = "Database error." };
        Assert.Empty(await Look(up));
        server.Answers = Answer;
        Assert.Empty(await Look(up));
    }
}
