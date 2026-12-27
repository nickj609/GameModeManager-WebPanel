using System.Diagnostics;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.DependencyInjection;

namespace GmmPanel.Tests;

// Pages about what a game server knows, with servers that don't answer: a page waits once, not for each of its questions, and
// says so rather than that there's nothing. Another server that can answer is asked instead
[Collection(AloneCollection.Name)]   // It measures how long pages take, and changes AgentConnection's waits
public sealed class SilentPagesTests : IAsyncLifetime
{
    private const string NoAnswer = "The server isn't answering. Try again in a moment.";
    private const string Everything = """
        {"players":1,"maxPlayers":10,"map":{"name":"de_dust2"},"roster":[],"data":[
          {"id":"simpleadmin","name":"CS2-SimpleAdmin","available":true,"lists":[
            {"id":"bans","label":"Bans","search":true,"flag":"@css/ban","filters":["active","all"],"actions":[]},
            {"id":"mutes","label":"Mutes","search":true,"flag":"@css/chat","filters":["active","all"],"actions":[]}]},
          {"id":"vipcore","name":"VIPCore","available":true,"lists":[{"id":"vips","label":"VIPs","search":true,"flag":"@css/root","filters":[],"actions":[]}]},
          {"id":"weaponpaints","name":"WeaponPaints","available":true,"database":"0A1B2C3D4E5F","lists":[]},
          {"id":"store","name":"cs2-store","available":true,"database":"0A1B2C3D4E5F","lists":[]},
          {"id":"k4system","name":"K4-System","available":true,"database":"0A1B2C3D4E5F","lists":[
            {"id":"ranks","label":"Ranks","search":true},{"id":"player","label":"Rank","search":true},{"id":"stats","label":"Stats","search":true},
            {"id":"missions","label":"Missions","search":true},{"id":"completed","label":"Completed missions","search":true},{"id":"pool","label":"All missions"},
            {"id":"achievements","label":"Achievements","search":true},{"id":"allachievements","label":"All achievements"}]}]}
        """;

    private readonly PanelApp _app = new();
    private readonly (TimeSpan Answer, TimeSpan Quiet) _waits = (AgentConnection.AnswerWait, AgentConnection.QuietFor);

    public Task InitializeAsync() => _app.InitializeAsync();

    public Task DisposeAsync()
    {
        (AgentConnection.AnswerWait, AgentConnection.QuietFor) = _waits;
        return _app.DisposeAsync();
    }

    // Both servers have every plugin, and stopped answering
    [Fact]
    public async Task APageWaitsOnceAndSaysNoServerAnswers()
    {
        foreach (string server in new[] { "Alpha", "Beta" })
            SetStatus(_app.Get<AgentRegistry>(), server, Everything);
        _app.Get<PanelStore>().Change(data => data.VipPerks = "## Silver\nReserved slot\n## Gold\nExtra health");
        (_app.Alpha.Hung, _app.Beta.Hung) = (true, true);
        PanelApp.Person player = _app.As(PanelApp.Player), visitor = _app.Visitor;

        async Task<(string Page, long Took, string Text)> ReadAsync(PanelApp.Person person, string url)
        {
            var clock = Stopwatch.StartNew();
            string text = await person.ReadAsync(url);
            return ($"{url} as {person.SteamId ?? "a visitor"}", clock.ElapsedMilliseconds, text);
        }
        var pages = await Task.WhenAll(new[] { "/stats?list=bans", "/stats?list=bans&search=word", "/stats", "/missions", "/missions?show=achievements", "/vip", "/skins", "/store" }
            .Select(url => ReadAsync(player, url)).Concat(new[] { "/stats?list=bans", "/missions" }.Select(url => ReadAsync(visitor, url))));
        Assert.All(pages, page => Assert.True(page.Text.Contains(NoAnswer), $"{page.Page} doesn't say so"));
        Assert.All(pages, page => Assert.True(page.Took < 6000, $"{page.Page} took {page.Took} ms"));   // 3 s, and a busy computer's extra
    }

    // A player's page for staff, as its server just hung: 15 s before it was seen as quiet
    [Fact]
    public async Task APlayersStaffPageDoesntWaitForAHungServer()
    {
        PanelApp.Person owner = _app.As(PanelApp.Owner);
        await owner.ReadAsync("/players/" + PanelApp.OnAlpha);   // Warmed up
        _app.Alpha.Hung = true;
        var clock = Stopwatch.StartNew();
        string page = await owner.ReadAsync("/players/" + PanelApp.OnAlpha);
        Assert.Contains(NoAnswer, page);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 6000);
    }

    // A database that always takes 4 seconds: the answer the first opening didn't wait for is there for the second
    [Fact]
    public async Task ASlowStoreOpensTheSecondTime()
    {
        SetStatus(_app.Get<AgentRegistry>(), "Alpha", Everything);
        _app.Alpha.Answers = command =>
        {
            if (command.Name == "store")
                Thread.Sleep(4000);
            return command.Name == "store" ? FakeServer.Rows(new Dictionary<string, string?> { ["credits"] = "31337", ["here"] = "no" }) : FakeServer.Rows();
        };
        PanelApp.Person player = _app.As(PanelApp.Player);
        Assert.Contains(NoAnswer, await player.ReadAsync("/store"));
        await Task.Delay(2500);
        var clock = Stopwatch.StartNew();
        string page = await player.ReadAsync("/store");
        Assert.DoesNotContain(NoAnswer, page);
        Assert.Matches("31.?337", page);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 2900);
        Assert.Equal(1, _app.Alpha.Asked("store"));
    }

    [Fact]
    public async Task AMissionsPageWithAnAnswerSaysWhatIsAndIsntThere()
    {
        SetStatus(_app.Get<AgentRegistry>(), "Alpha", Everything);
        _app.Alpha.Answers = _ => FakeServer.Rows();
        string page = await _app.As(PanelApp.Player).ReadAsync("/missions");
        Assert.Contains("Connect to a server to get today's missions.", page);
        Assert.DoesNotContain(NoAnswer, page);
        page = await _app.As(PanelApp.Player).ReadAsync("/missions?show=achievements");
        Assert.Contains("No achievements yet.", page);
        Assert.DoesNotContain(NoAnswer, page);
    }

    // ---------- The next server ----------

    [Fact]
    public async Task AQuestionGoesToTheNextServerWhenOneRefusesOrStaysSilent()
    {
        var registry = new AgentRegistry();
        var servers = new[] { "Alpha", "Bravo", "Charlie" }.Select(name => new FakeServer(registry, name)).ToList();
        var data = new PublicData(registry);
        foreach (FakeServer bad in servers)
        {
            bad.Answers = _ => new ResultMessage { Ok = false, Message = "Database error." };
            for (int page = 1; page <= 10; page++)
                Assert.True((await data.PublicAsync("simpleadmin", "bans", page, "refused by " + bad.Connection.Server, "")).Ok);
            bad.Answers = _ => FakeServer.Rows();
        }

        servers[0].Hung = true;
        var clock = Stopwatch.StartNew();
        var answers = await Task.WhenAll(Enumerable.Range(1, 20).Select(page => data.PublicAsync("simpleadmin", "bans", page, "", "")));
        Assert.All(answers, answer => Assert.True(answer.Ok));
        Assert.InRange(clock.ElapsedMilliseconds, 500, 4000);   // Its turn, then the next one's answer
        Assert.InRange(servers[0].Asked("query"), 11, 30);      // It was asked first for some of them

        foreach (FakeServer server in servers)
            server.Answers = _ => new ResultMessage { Ok = false, Message = "Database error." };
        servers[0].Hung = false;
        Assert.Equal((false, "Database error."), (await data.PublicAsync("simpleadmin", "bans", 1, "nobody", "") is var none ? none.Ok : true, none.Message));
    }

    // A question keeps its server whatever another one says, so no server gets a say in more than its own share of the lists
    [Fact]
    public async Task OnlyTheQuestionsOwnServerIsAskedWhileItAnswers()
    {
        var registry = new AgentRegistry();
        var servers = new[] { "Alpha", "Bravo", "Charlie" }.Select(name => new FakeServer(registry, name)).ToList();
        var data = new PublicData(registry);
        for (int page = 1; page <= 30; page++)
            Assert.True((await data.PublicAsync("simpleadmin", "bans", page, "", "")).Ok);
        Assert.Equal(30, servers.Sum(s => s.Asked("query")));
        Assert.All(servers, server => Assert.InRange(server.Asked("query"), 1, 25));
    }

    // Up to 2.6 GameModeManager sleeps while nobody's on the server, with its link up; a server that went quiet a moment ago
    // may well stay so. Neither is asked while another one can answer
    [Fact]
    public async Task AServerThatMayNotAnswerComesLast()
    {
        AgentConnection.AnswerWait = TimeSpan.FromMilliseconds(200);
        var registry = new AgentRegistry();
        var old = new FakeServer(registry, "Alpha", version: "2.6.0");
        var fresh = new FakeServer(registry, "Bravo", version: "2.7.0");
        var hung = new FakeServer(registry, "Charlie", version: "2.7.0") { Hung = true };
        Assert.False((await hung.Connection.RunAsync("query", new() { ["source"] = "simpleadmin", ["list"] = "bans" }, "", "Test")).Ok);
        var data = new PublicData(registry);
        List<string> Order(string question) => data.Order(registry.All(), question).Select(v => v.Name).ToList();
        for (int question = 0; question < 50; question++)
            Assert.Equal("Bravo", Order($"{question}")[0]);

        for (int page = 1; page <= 20; page++)
            Assert.True((await data.PublicAsync("simpleadmin", "bans", page, "", "")).Ok);
        Assert.Equal((0, 20, 1), (old.Asked("query"), fresh.Asked("query"), hung.Asked("query")));

        fresh.Disconnect();   // Alone, the old one is asked all the same
        Assert.True((await data.PublicAsync("simpleadmin", "bans", 1, "later", "")).Ok);
        Assert.Equal(1, old.Asked("query"));

        // Someone on it: awake
        SetStatus(registry, "Alpha", """{"players":1,"maxPlayers":10}""");
        Assert.False(ServerNote.MayNotAnswer(registry.Get("Alpha")));
    }

    [Fact]
    public async Task TheFirstGoodAnswerCountsEvenFromTheOneThatWasSlow()
    {
        var slow = new TaskCompletionSource<CommandResult>();
        var never = new TaskCompletionSource<CommandResult>();
        Task<CommandResult?> answer = Waiting.FirstAsync(new Func<Task<CommandResult>>[] { () => slow.Task, () => Task.FromResult(new CommandResult(false, "No.")), () => never.Task });
        await Task.Delay(Waiting.Turn + TimeSpan.FromMilliseconds(300));
        Assert.False(answer.IsCompleted);
        slow.SetResult(new CommandResult(true, "Yes."));
        Assert.Equal("Yes.", (await answer)!.Message);
        Assert.Null(await Waiting.FirstAsync(Array.Empty<Func<Task<CommandResult>>>()));
    }

    // Quiet is for a server that says nothing at all: one question it's slow with doesn't shut it out for a minute
    [Fact]
    public async Task AServerThatAnswersOtherQuestionsIsntQuiet()
    {
        AgentConnection.AnswerWait = TimeSpan.FromMilliseconds(500);
        var server = new FakeServer(new AgentRegistry(), "Production") { Hung = true };
        Task<CommandResult> slow = server.Connection.RunAsync("query", new(), "", "Test");
        await Task.Delay(100);
        server.Hung = false;
        Assert.True((await server.Connection.RunAsync("query", new(), "", "Test")).Ok);
        Assert.False((await slow).Ok);
        Assert.False(server.Connection.Quiet);

        server.Hung = true;
        Assert.False((await server.Connection.RunAsync("query", new(), "", "Test")).Ok);
        Assert.True(server.Connection.Quiet);
        Assert.True(AgentConnection.QuietFor > _waits.Answer * 2);
    }

    internal static void SetStatus(AgentRegistry registry, string server, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        registry.Get(server).SetStatus(document.Deserialize<StatusSnapshot>(AgentProtocol.Json)!, document.RootElement);
    }
}
