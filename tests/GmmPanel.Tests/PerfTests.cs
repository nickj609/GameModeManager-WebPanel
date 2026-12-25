using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Tests;

// The panel's speed-ups: a page may get its answer sooner, never a different one, and never more rights.
// A page's wait is measured on FakeTime, moved by hand, so no test depends on how busy the machine is; the few waits on
// real time (an answer handled on the thread pool) only have an upper bound. On their own (Alone), beside no other class.
[Collection(AloneCollection.Name)]
public sealed class PerfTests : IDisposable
{
    private const string Player = "76561198000000003";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);
    // Only for what the thread pool does: far longer than it takes, so a slow machine still passes
    private static readonly TimeSpan Ample = TimeSpan.FromSeconds(10);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gmmpanel-tests-" + Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry = new();
    private readonly AccessService _rights;
    private readonly PanelUser _player;
    private readonly List<FakeSocket> _sockets = new();
    private readonly FakeTime _time = new();

    public PerfTests()
    {
        _store = new PanelStore(_folder);
        _rights = new AccessService(_registry, new MemoryCache(new MemoryCacheOptions()), new Vips(_registry, _store)) { PageWait = Wait, Time = _time };
        _player = PanelUser.ForTask(Player, "Player", _store);
    }

    public void Dispose()
    {
        // Questions still out end now, not 15 s after the test
        foreach (FakeSocket socket in _sockets)
            socket.AnswerAll(ok: false);
        try { TestFolder.Delete(_folder); } catch (IOException) { }
    }

    // ---------- The Manage page's revision ----------

    [Fact]
    public void WhoIsOnMovesNoRevisionButIsKept()
    {
        ServerView view = _registry.Get("Test");
        Send(view, Status(players: 1, ping: 20, score: 3));
        long before = view.Revision;

        Send(view, Status(players: 1, ping: 35, score: 5));

        Assert.Equal(before, view.Revision);
        Assert.Equal(35, view.Status!.Roster![0].Ping);
        Assert.Equal(5, view.Status.Roster[0].Score);
    }

    [Fact]
    public void WhatManageShowsMovesTheRevision()
    {
        ServerView view = _registry.Get("Test");
        Send(view, Status(players: 1, ping: 20, score: 3));
        long before = view.Revision;

        Send(view, Status(players: 2, ping: 20, score: 3));
        Assert.Equal(before + 1, view.Revision);

        Send(view, Status(players: 2, ping: 20, score: 3, map: "de_mirage"));
        Assert.Equal(before + 2, view.Revision);
        Assert.Contains(view.Events, e => e.Name == "map");
    }

    // The page also redraws when what the viewer may do there changes
    [Fact]
    public void StampFollowsWhatTheRightsAllow()
    {
        var one = new Access(true, false, new HashSet<string> { "@css/generic", "@css/ban" }, new List<string> { "#mod" });
        var same = new Access(true, false, new HashSet<string> { "@css/ban", "@css/generic" }, new List<string> { "#mod" });
        var more = new Access(true, false, new HashSet<string> { "@css/generic", "@css/ban", "@css/kick" }, new List<string> { "#mod" });

        Assert.Equal(one.Stamp, same.Stamp);
        Assert.NotEqual(one.Stamp, more.Stamp);
        Assert.NotEqual(Access.Visitor.Stamp, new Access(true, false, new(), new()).Stamp);
    }

    // ---------- Admin rights: a slow or hung server ----------

    [Fact]
    public async Task HungServerHoldsAPageOnlyBrieflyAndGrantsNothing()
    {
        Online("Hung", answers: false);

        Task<Access> asked = _rights.ForAsync(_player, "Hung", quick: true);
        _time.Advance(Wait - TimeSpan.FromMilliseconds(1));
        Assert.False(asked.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        Access access = await asked.WaitAsync(Ample);

        Assert.False(access.IsStaff);
        Assert.Empty(access.Flags);
        // Nothing kept from a question that wasn't answered
        Assert.Empty(_rights.Cached(_player, "Hung").Flags);
    }

    // One wait for all: had the servers been asked one after another, the second hung one would still be waiting
    [Fact]
    public async Task ManyServersAreAskedAtOnce()
    {
        Online("One", answers: true);
        Online("Hung", answers: false);
        Online("Two", answers: true);
        Online("Also hung", answers: false);

        var asked = _rights.ForAllAsync(_player, new[] { "One", "Hung", "Two", "Also hung" }, quick: true);
        _time.Advance(Wait);
        var all = await asked.WaitAsync(Ample);

        Assert.True(all["One"].Has(Flags.Generic));
        Assert.True(all["two"].Has(Flags.Generic));
        Assert.False(all["Hung"].IsStaff);
        Assert.False(all["Also hung"].IsStaff);
    }

    // A server that answers at once keeps no page waiting, whatever the clock does
    [Fact]
    public async Task AQuickAnswerNeedsNoWait()
    {
        Online("Quick", answers: true);

        Access access = await _rights.ForAsync(_player, "Quick", quick: true).WaitAsync(Ample);

        Assert.True(access.Has(Flags.Generic));
        Assert.Equal(0, _time.Waiting);
    }

    [Fact]
    public async Task AnActionWaitsForTheServersAnswer()
    {
        FakeSocket socket = Online("Slow", answers: false);
        Task<Access> asked = _rights.ForAsync(_player, "Slow");

        _time.Advance(Wait * 10);
        Assert.False(asked.IsCompleted);
        socket.AnswerAll(ok: true);

        Assert.True((await asked.WaitAsync(Ample)).Has(Flags.Generic));
    }

    // A page asking while an earlier question is still out waits only what's left of that question's wait
    [Fact]
    public async Task ALaterPageWaitsOnlyWhatsLeft()
    {
        Online("Hung", answers: false);
        Task<Access> first = _rights.ForAsync(_player, "Hung", quick: true);
        _time.Advance(Wait / 2);
        Task<Access> second = _rights.ForAsync(_player, "Hung", quick: true);

        _time.Advance(Wait / 2);

        Assert.False((await first.WaitAsync(Ample)).IsStaff);
        Assert.False((await second.WaitAsync(Ample)).IsStaff);
    }

    [Fact]
    public async Task AnAnswerAfterThePageGaveUpIsKept()
    {
        FakeSocket socket = Online("Slow", answers: false);
        Task<Access> page = _rights.ForAsync(_player, "Slow", quick: true);
        _time.Advance(Wait);
        Assert.False((await page.WaitAsync(Ample)).IsStaff);

        socket.AnswerAll(ok: true);

        Assert.True(await Eventually(() => _rights.Cached(_player, "Slow").IsStaff));
        Assert.True((await _rights.ForAsync(_player, "Slow", quick: true)).Has(Flags.Generic));
        Assert.Equal(1, socket.Asked("whois"));
    }

    [Fact]
    public async Task OneQuestionAtATimeForTheSameAnswer()
    {
        FakeSocket socket = Online("Slow", answers: false);
        Task<Access> first = _rights.ForAsync(_player, "Slow");
        Task<Access> second = _rights.ForAsync(_player, "Slow");

        socket.AnswerAll(ok: true);

        Assert.True((await first).IsStaff);
        Assert.True((await second).IsStaff);
        Assert.Equal(1, socket.Asked("whois"));
    }

    [Fact]
    public async Task ForgottenRightsArentKeptFromAQuestionAskedBefore()
    {
        FakeSocket socket = Online("Slow", answers: false);
        Task<Access> asked = _rights.ForAsync(_player, "Slow");

        // Their rights changed through the panel while the server was being asked
        _rights.Forget(Player);
        socket.AnswerAll(ok: true);
        await asked;

        Assert.False(_rights.Cached(_player, "Slow").IsStaff);
    }

    [Fact]
    public async Task AServerThatCantSayGivesAPlayer()
    {
        FakeSocket socket = Online("Old", answers: false);
        Task<Access> asked = _rights.ForAsync(_player, "Old");
        socket.AnswerAll(ok: false);

        Access access = await asked;

        Assert.True(access.SignedIn);
        Assert.False(access.IsStaff);
        Assert.Empty(access.Flags);
    }

    // ---------- Static files ----------

    [Fact]
    public void OnlyThisBuildsAddressesAreKeptForAYear()
    {
        const string year = "public, max-age=31536000, immutable", hour = "public, max-age=3600";
        Assert.Equal(year, StaticAssets.CacheControl("/css/site.css", StaticAssets.Version, fromSource: false));
        Assert.Equal(hour, StaticAssets.CacheControl("/css/site.css", null, fromSource: false));
        Assert.Equal(hour, StaticAssets.CacheControl("/css/site.css", "00000000", fromSource: false));
        Assert.Equal("no-cache", StaticAssets.CacheControl("/css/site.css", StaticAssets.Version, fromSource: true));
        // Never changed under their name
        Assert.Equal(year, StaticAssets.CacheControl("/fonts/barlow-500.woff2", null, fromSource: false));
        Assert.Equal(year, StaticAssets.CacheControl("/js/htmx-2.0.11.min.js", null, fromSource: false));
        Assert.Equal(hour, StaticAssets.CacheControl("/js/panel.js", null, fromSource: false));
        Assert.Equal("no-cache", StaticAssets.CacheControl("/fonts/barlow-500.woff2", null, fromSource: true));
    }

    [Fact]
    public void PagesAreNeverCompressed()
    {
        Assert.DoesNotContain("text/html", StaticAssets.Compressed);
        Assert.Contains("text/css", StaticAssets.Compressed);
        Assert.True(StaticAssets.IsFile("/css/site.css"));
        Assert.True(StaticAssets.IsFile("/status.json"));
        Assert.False(StaticAssets.IsFile("/"));
        Assert.False(StaticAssets.IsFile("/servers/Production"));
        Assert.False(StaticAssets.IsFile("/moderate"));
    }

    // ---------- Helpers ----------

    private static string Status(int players, int ping, int score, string map = "de_dust2") =>
        $$"""{"players":{{players}},"maxPlayers":10,"map":{"name":"{{map}}"},"roster":[{"steamId":"76561198000000010","name":"A","team":"CT","score":{{score}},"ping":{{ping}}}]}""";

    private static void Send(ServerView view, string status)
    {
        using JsonDocument document = JsonDocument.Parse(status);
        view.SetStatus(document.Deserialize<StatusSnapshot>(AgentProtocol.Json)!, document.RootElement);
    }

    // A connected server whose GameModeManager answers "whois" with a moderator's flags at once, or not until told
    private FakeSocket Online(string name, bool answers)
    {
        var socket = new FakeSocket { Answers = answers };
        socket.Connection = new AgentConnection(name, socket, new HelloMessage { Protocol = 1, Server = name }, "hash");
        _registry.Claim(name, socket.Connection);
        Send(_registry.Get(name), Status(players: 0, ping: 0, score: 0));
        _sockets.Add(socket);
        return socket;
    }

    // For what's handed to the thread pool (an answer kept after the page gave up): checked until it holds, or Ample
    private static async Task<bool> Eventually(Func<bool> check)
    {
        var clock = Stopwatch.StartNew();
        while (!check())
        {
            if (clock.Elapsed > Ample)
                return false;
            await Task.Delay(10);
        }
        return true;
    }

    private sealed class FakeSocket : WebSocket
    {
        private readonly ConcurrentQueue<CommandMessage> _sent = new();
        private readonly ConcurrentQueue<CommandMessage> _waiting = new();
        public AgentConnection Connection { get; set; } = null!;
        public bool Answers { get; init; }

        public int Asked(string name) => _sent.Count(c => c.Name == name);

        public void AnswerAll(bool ok)
        {
            while (_waiting.TryDequeue(out CommandMessage? command))
                Connection.Complete(Answer(command, ok));
        }

        private static ResultMessage Answer(CommandMessage command, bool ok) => new()
        {
            Id = command.Id,
            Ok = ok,
            Data = ok ? new DataPage { Rows = { new() { ["steamid"] = command.Args.GetValueOrDefault("steamid"), ["flags"] = "@css/generic @css/kick", ["groups"] = "#moderator", ["immunity"] = "10" } } } : null
        };

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            CommandMessage command = JsonSerializer.Deserialize<CommandMessage>(buffer.AsSpan(), AgentProtocol.Json)!;
            _sent.Enqueue(command);
            // At once, before SendAsync returns: the command already waits for its answer, so nothing races
            if (Answers)
                Connection.Complete(Answer(command, ok: true));
            else
                _waiting.Enqueue(command);
            return Task.CompletedTask;
        }

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public override void Dispose() { }
    }
}
