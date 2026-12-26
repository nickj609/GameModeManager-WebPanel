using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// What pages say about a state: Setup after a refusal, a server that's gone, a task done on some servers, and the names that
// come from the panel's own lists in another language
[Collection(AloneCollection.Name)]
public sealed class PageWordsTests(PanelApp app) : IClassFixture<PanelApp>
{
    private PanelApp.Person Owner => app.As(PanelApp.Owner);

    // A wrong code, or a server refused, brings the form back with the name that was typed
    [Fact]
    public async Task SetupKeepsWhatWasTyped()
    {
        var admins = app.Get<PanelStore>().Current.Admins;
        PanelApp.Person first = app.Stranger();
        await first.PostAsync("/lang", "code=en&back=/");   // Has its token before every page goes to /setup
        try
        {
            app.Get<PanelStore>().Change(data => data.Admins = new());
            Assert.True(app.Get<SetupState>().Needed);
            Assert.Contains("The setup code is in the panel's log, in <code>data/logs</code>.", await first.ReadAsync("/setup"));
            foreach (string code in Enumerable.Repeat("XXXXX-XXXXX", 11))   // The last one is over the limit of 10 a minute
            {
                string page = await (await first.PostAsync("/setup?handler=Code", $"code={code}&name=Alex Example")).Content.ReadAsStringAsync();
                Assert.Contains("role=\"alert\"", page);
                Assert.Equal("Alex Example", new PageForm(page, "handler=Code")["name"]);
            }
        }
        finally
        {
            app.Get<PanelStore>().Change(data => data.Admins = admins);
        }

        string refused = await (await Owner.PostAsync("/setup?handler=Server", "name=Deathmatch&agentUrl=nonsense")).Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", refused);
        Assert.Equal("Deathmatch", new PageForm(refused, "handler=Server")["name"]);
        Assert.Equal("nonsense", new PageForm(refused, "handler=Server")["agentUrl"]);
    }

    // Waiting isn't a fault: no red dot, on the page or in what it polls
    [Fact]
    public async Task SetupWaitsWithoutARedDot()
    {
        app.Get<PanelStore>().Change(data => data.Servers.Add(new ServerEntry { Name = "Waiting" }));
        try
        {
            foreach (string page in new[] { "/setup?server=Waiting", "/setup?handler=Wait&server=Waiting" })
            {
                string html = await Owner.ReadAsync(page);
                Assert.Contains("<span class=\"ind caution\">Waiting for the server to connect</span>", html);
                Assert.DoesNotContain("ind warn", html);
            }
        }
        finally
        {
            app.Get<PanelStore>().Change(data => data.Servers.RemoveAll(s => s.Name == "Waiting"));
        }
    }

    // Site settings, Servers: offline since when for a server that was on, also from before the panel last started; "Not
    // connected yet" only for one that never was
    [Fact]
    public async Task AServerThatWasOnIsOfflineNotNew()
    {
        app.Get<PanelStore>().Change(data => data.Servers.AddRange(new[] { "Gone", "Earlier", "Never" }.Select(name => new ServerEntry { Name = name })));
        try
        {
            new FakeServer(app.Get<AgentRegistry>(), "Gone").Disconnect();
            app.Get<History>().OnStatus("Earlier", PanelApp.Playing());
            string page = await Owner.ReadAsync("/site");
            string Row(string name)
            {
                int at = page.IndexOf($"title=\"Offline\">{name}</span>", StringComparison.Ordinal);
                Assert.True(at > 0, name);
                return page[at..page.IndexOf("</small>", at, StringComparison.Ordinal)];
            }
            foreach (string name in new[] { "Gone", "Earlier" })
            {
                Assert.Contains("<span>Offline</span>", Row(name));
                Assert.DoesNotContain("Not connected yet", Row(name));
            }
            Assert.Contains("Not connected yet", Row("Never"));
        }
        finally
        {
            app.Get<PanelStore>().Change(data => data.Servers.RemoveAll(s => s.Name is "Gone" or "Earlier" or "Never"));
        }
    }

    // Done on every server: green. On some: amber, and it stays. On none: red
    [Fact]
    public async Task ATaskDoneOnSomeServersIsNotAFailure()
    {
        var (alpha, beta) = (app.Alpha.Answers, app.Beta.Answers);
        static ResultMessage No(CommandMessage command) => new() { Ok = false, Message = "The map isn't on this server." };
        async Task<string> RunAsync() => await (await Owner.PostAsync("/tasks?handler=Run", "kind=map&map=de_mirage&servers=Alpha&servers=Beta")).Content.ReadAsStringAsync();
        try
        {
            string all = await RunAsync();
            Assert.Contains("class=\"toast ok\"", all);
            app.Beta.Answers = command => command.Name == "change_map" ? No(command) : beta(command);
            string some = await RunAsync();
            Assert.Contains("class=\"toast part\"", some);
            Assert.Contains("Done on 1 of 2 servers.", some);
            app.Alpha.Answers = command => command.Name == "change_map" ? No(command) : alpha(command);
            Assert.Contains("class=\"toast err\"", await RunAsync());
        }
        finally
        {
            (app.Alpha.Answers, app.Beta.Answers) = (alpha, beta);
        }
    }

    // Names from the panel's own lists: the fonts, the icons, the phone menu's groups and when a setting applies
    [Fact]
    public async Task ListsOfThePanelsOwnAreTranslated()
    {
        string before = app.Get<PanelStore>().Current.Site.Language;
        app.Get<PanelStore>().Change(data => data.Site.Language = "de");
        try
        {
            string page = await Owner.ReadAsync("/site");
            foreach (string said in new[] { ">Schrift deines Geräts<", ">Rund (wo das Gerät sie hat)<", ">Barlow Condensed<", ">Herz<", ">Pokal<", ">YouTube<" })
                Assert.Contains(said, page);
            foreach (string english in new[] { "Your device's font", ">Heart<", ">Trophy<", "<span>Pictures</span>", "<span>People</span>" })
                Assert.DoesNotContain(english, page);
        }
        finally
        {
            app.Get<PanelStore>().Change(data => data.Site.Language = before);
        }
    }

    // Every icon of the two lists has a name
    [Fact]
    public void EveryIconHasAName() => Assert.All(LinkEntry.Icons.Concat(MenuLink.Icons), icon => Assert.Contains(icon, IconNames.All.Keys));
}
