using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Pages;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// What the panel asks of the game servers: the bell asks nothing (it reads the rights pages found), staff count only the
// reports and appeals of their own servers, public reads are spread over the servers, and a skin is saved once per
// database, in parallel, within a deadline
public sealed class PanelLoadTests : IDisposable
{
    private const string Player = "76561198000000003", Other = "76561198000000004";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly AgentRegistry _registry = new();
    private readonly List<FakeSocket> _sockets = new();
    private readonly PanelStore _store;
    private readonly AccessService _rights;

    public PanelLoadTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "panel.json"), """{"servers":[{"name":"Production"},{"name":"Surf"}]}""");
        _store = new PanelStore(_folder);
        _rights = new AccessService(_registry, new MemoryCache(new MemoryCacheOptions()), new Vips(_registry, _store)) { PageWait = TimeSpan.FromSeconds(3) };
    }

    public void Dispose()
    {
        foreach (FakeSocket socket in _sockets)
            socket.Release();
        TestFolder.Delete(_folder);
    }

    // ---------- The bell ----------

    // Nothing is asked: what isn't known reads as null, and what a page asked is read back
    [Fact]
    public async Task TheBellAsksNoServer()
    {
        FakeSocket production = Online("Production", Whois, flags: "@css/generic @css/kick");
        FakeSocket surf = Online("Surf", Whois);
        PanelUser user = PanelUser.ForTask(Player, "Player", _store);

        Dictionary<string, Access?> known = BellModel.Known(user, _store, _rights);
        Assert.All(known.Values, Assert.Null);
        Assert.Null(BellModel.Highest(known));   // Not known: no role news
        Assert.Equal(0, production.Asked("whois") + surf.Asked("whois"));

        await _rights.ForAllAsync(user, new[] { "Production", "Surf" });   // A page asking, as the home page does
        known = BellModel.Known(user, _store, _rights);
        Assert.True(known["Production"]!.Has("@css/kick"));
        Assert.Equal("Moderator", BellModel.Highest(known)!.RoleName);
        Assert.Equal(1, production.Asked("whois"));
        Assert.Equal(1, surf.Asked("whois"));
    }

    // Staff count the open reports and appeals of the servers where they may answer them; panel admins count all
    [Fact]
    public async Task OpenCountsAreOfTheViewersServers()
    {
        Online("Production", Whois, flags: "@css/generic @css/kick @css/unban");
        Online("Surf", Whois);
        var tickets = new Tickets(_store, NullLogger<Tickets>.Instance);
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "report", Server = "Production", SteamId = "1", TargetSteamId = Other, Text = "Aimbot on every round." }));
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "report", Server = "Surf", SteamId = "2", TargetSteamId = Other, Text = "Aimbot on every round." }));
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "appeal", SteamId = "3", TargetSteamId = "3", Text = "Please lift it, I was wrong.", Servers = new() { "Surf" } }));
        PanelUser user = PanelUser.ForTask(Player, "Player", _store);

        AllServers all = await AllServers.LoadAsync(user, _store, _registry, tickets, _rights);
        Assert.Equal(1, all.Reports);
        Assert.Equal(0, all.Appeals);   // The appeal is about Surf's ban

        var known = BellModel.Known(user, _store, _rights);
        Assert.Equal(1, tickets.Open("report", BellModel.From(user, known, PanelPermissions.Need("reports")), user.Self));
        Assert.Equal(0, tickets.Open("appeal", BellModel.From(user, known, PanelPermissions.Need("appeals")), user.Self));
        Assert.Null(BellModel.From(PanelUser.ForTask(Player, "Player", Admins(Player)), known, "@css/kick"));   // Every server
    }

    // ---------- Public reads ----------

    // Each question has its server while the servers stay up; questions spread over all of them; a server going away moves
    // only its own
    [Fact]
    public void PublicReadsSpreadOverTheServers()
    {
        var data = new PublicData(_registry);
        var servers = new[] { "Alpha", "Bravo", "Charlie" }.Select(_registry.Get).ToList();
        var questions = Enumerable.Range(1, 300).Select(page => $"public|simpleadmin|bans|{page}||active").ToList();

        var first = questions.ToDictionary(q => q, q => data.Order(servers, q)[0].Name);
        Assert.All(questions, q => Assert.Equal(first[q], data.Order(servers, q)[0].Name));
        Assert.All(servers, server => Assert.InRange(first.Values.Count(name => name == server.Name), 50, 150));

        var left = servers.Where(s => s.Name != "Alpha").ToList();
        Assert.All(questions.Where(q => first[q] != "Alpha"), q => Assert.Equal(first[q], data.Order(left, q)[0].Name));
        Assert.Empty(data.Order(new List<ServerView>(), "x"));
    }

    // ---------- Skins ----------

    // A list per database, the server the player is on first; servers that don't say which database stand apart
    [Fact]
    public void SkinsPlanOneWritePerDatabase()
    {
        Online("Alpha", Saves, database: "one");
        Online("Bravo", Saves, database: "one", on: Player);
        Online("Charlie", Saves, database: "two");
        Online("Delta", Saves, database: null);
        Online("Echo", Saves, database: null);
        var (databases, unknown) = new Skins(_registry).Plan(PanelUser.ForTask(Player, "Player", _store));

        Assert.Equal(new[] { "Bravo,Alpha", "Charlie" }, databases.Select(d => string.Join(',', d)));
        Assert.Equal(new[] { "Delta", "Echo" }, unknown);
    }

    [Fact]
    public async Task ASkinIsWrittenOncePerDatabase()
    {
        var sockets = new[] { Online("Alpha", Saves, database: "one"), Online("Bravo", Saves, database: "one", on: Player), Online("Charlie", Saves, database: "two"), Online("Delta", Saves, database: null) };
        var (result, missed) = await new Skins(_registry).SaveAsync(PanelUser.ForTask(Player, "Player", _store), new() { ["weapon"] = "7", ["paint"] = "44" });

        Assert.True(result.Ok);
        Assert.Empty(missed);
        Assert.Equal(new[] { 0, 1, 1, 1 }, sockets.Select(s => s.Asked("skin_set")));   // Bravo (they're on it) for "one"
    }

    // A hung server holds the save up no longer than the deadline; its database is missed, the others aren't. One that
    // refuses passes the write to the next server on its database
    [Fact]
    public async Task AHungServerCostsTheDeadlineAtMost()
    {
        FakeSocket hung = Online("Alpha", _ => null, database: "one");
        Online("Bravo", Saves, database: "two");
        FakeSocket refuses = Online("Charlie", _ => false, database: "three");
        FakeSocket shares = Online("Delta", Saves, database: "three");
        var skins = new Skins(_registry) { Deadline = TimeSpan.FromSeconds(2) };   // Long enough for the others to answer on a busy machine

        var clock = Stopwatch.StartNew();
        var (result, missed) = await skins.SaveAsync(PanelUser.ForTask(Player, "Player", _store), new() { ["weapon"] = "7", ["paint"] = "44" });

        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));   // An unanswered question waits 15 s
        Assert.True(result.Ok);
        Assert.Equal(new[] { "Alpha" }, missed);
        Assert.Equal(1, hung.Asked("skin_set"));
        Assert.Equal(1, refuses.Asked("skin_set"));
        Assert.Equal(1, shares.Asked("skin_set"));
    }

    // ---------- Helpers ----------

    // A store whose panel.json lists this SteamID as a panel admin
    private PanelStore Admins(string steamId)
    {
        string folder = Path.Combine(_folder, "admins");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "panel.json"), $$"""{"admins":[{"steamId":"{{steamId}}","name":"Owner","role":"admin"}]}""");
        return new PanelStore(folder);
    }

    // Answers whois (with the flags Online was given), and nothing else
    private static bool? Whois(CommandMessage command) => command.Name == "whois" ? true : null;

    private static bool? Saves(CommandMessage command) => true;

    // A connected server that answers as told (true ok, false refused, null never), with WeaponPaints on a database and
    // maybe the player on it
    private FakeSocket Online(string name, Func<CommandMessage, bool?> answer, string? database = "", string? on = null, string flags = "")
    {
        var socket = new FakeSocket(answer, flags);
        socket.Connection = new AgentConnection(name, socket, new HelloMessage { Protocol = 1, Server = name }, "hash");
        _registry.Claim(name, socket.Connection);
        string roster = on == null ? "[]" : $$"""[{"steamId":"{{on}}","name":"P"}]""";
        string skins = database == "" ? "" : $$""","data":[{"id":"weaponpaints","name":"WeaponPaints","available":true{{(database == null ? "" : $",\"database\":\"{database}\"")}},"lists":[]}]""";
        string status = $$"""{"players":0,"maxPlayers":10,"map":{"name":"de_dust2"},"roster":{{roster}}{{skins}}}""";
        using JsonDocument document = JsonDocument.Parse(status);
        _registry.Get(name).SetStatus(document.Deserialize<StatusSnapshot>(AgentProtocol.Json)!, document.RootElement);
        _sockets.Add(socket);
        return socket;
    }

    private sealed class FakeSocket(Func<CommandMessage, bool?> answer, string flags) : WebSocket
    {
        private readonly ConcurrentQueue<CommandMessage> _sent = new();
        private readonly ConcurrentQueue<CommandMessage> _waiting = new();
        public AgentConnection Connection { get; set; } = null!;

        public int Asked(string name) => _sent.Count(c => c.Name == name);

        // Questions still out end now, not 15 s after the test
        public void Release()
        {
            while (_waiting.TryDequeue(out CommandMessage? command))
                Connection.Complete(new ResultMessage { Id = command.Id, Ok = false, Message = "Gone." });
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            CommandMessage command = JsonSerializer.Deserialize<CommandMessage>(buffer.AsSpan(), AgentProtocol.Json)!;
            _sent.Enqueue(command);
            if (answer(command) is not bool ok)
                _waiting.Enqueue(command);
            else
                _ = Task.Run(() => Connection.Complete(new ResultMessage
                {
                    Id = command.Id,
                    Ok = ok,
                    Message = ok ? "" : "Refused.",
                    Data = command.Name == "whois" ? new DataPage { Rows = { new() { ["flags"] = flags, ["groups"] = "", ["immunity"] = "0" } } } : null
                }));
            return Task.CompletedTask;
        }

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) => throw new NotSupportedException();
        public override void Dispose() { }
    }
}
