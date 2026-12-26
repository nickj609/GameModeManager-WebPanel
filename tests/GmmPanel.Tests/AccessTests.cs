using System.Net;
using GmmPanel.Agents;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Routing;

namespace GmmPanel.Tests;

// Who may open what, asked of the real panel over HTTP: a page or handler that loses its check, or a page made public by
// mistake, fails here. The people are PanelApp's: a visitor, a player, a moderator of Alpha, a moderator of Beta only, an
// admin of Alpha only (panel.json) and a panel admin.
[Collection(AloneCollection.Name)]
public sealed class AccessTests(PanelApp app) : IClassFixture<PanelApp>
{
    private const string Open = "open", SignIn = "sign in", Denied = "denied", Missing = "missing";
    private static readonly string?[] People = [null, PanelApp.Player, PanelApp.ModAlpha, PanelApp.ModBeta, PanelApp.AdminAlpha, PanelApp.Owner];

    // What a request came to: the page, the sign-in page, "Access denied" (a part of a page answers 401 and 403), no such
    // page, or another address
    private static string Outcome(HttpResponseMessage answer)
    {
        string to = answer.Headers.Location is { } location ? location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString : "";
        return answer.StatusCode switch
        {
            HttpStatusCode.OK or HttpStatusCode.NoContent => Open,
            HttpStatusCode.Redirect when to.StartsWith("/signin?ReturnUrl=", StringComparison.OrdinalIgnoreCase) => SignIn,
            HttpStatusCode.Redirect when to.Split('?')[0] == "/denied" => Denied,
            HttpStatusCode.Redirect => "to " + to.Split('#')[0],
            HttpStatusCode.NotFound => Missing,
            _ => ((int)answer.StatusCode).ToString()
        };
    }

    // "GET /address", or "POST /address a=1&b=2"
    private static Task<HttpResponseMessage> Send(PanelApp.Person person, string request)
    {
        string[] parts = request.Split(' ', 3);
        return parts[0] == "GET" ? person.GetAsync(parts[1]) : person.PostAsync(parts[1], parts.Length > 2 ? parts[2] : "");
    }

    [Theory]
    //                                                                          visitor  player  Alpha's mod  Beta's mod  Alpha's admin  panel admin
    // One player, for staff
    [InlineData("GET /players/{alice}?server=Alpha",                             SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("GET /players/{alice}?server=Beta",                              SignIn, Denied, Denied,      Open,       Open,          Open)]
    [InlineData("POST /players/{alice}?server=Alpha&handler=Act pick=",          SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("POST /players/{alice}?server=Alpha&handler=Note text=",         SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("POST /players/{alice}?server=Alpha&handler=DeleteNote id=none", SignIn, Denied, Open,        Denied,     Open,          Open)]
    // A report from Alpha
    [InlineData("GET /tickets/{report}",                                         SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("GET /tickets/none",                                             SignIn, Denied, Denied,      Denied,     Denied,        Denied)]
    [InlineData("POST /tickets/{report}?handler=Answer pick=",                   SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("POST /tickets/{report}?handler=Comment text=",                  SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("POST /tickets/{report}?handler=Claim claim=false",              SignIn, Denied, Open,        Denied,     Open,          Open)]
    // Moderation
    [InlineData("GET /moderate?server=Alpha",                                    SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("GET /moderate?server=Beta",                                     SignIn, Denied, Denied,      Open,       Open,          Open)]
    [InlineData("GET /moderate?server=Alpha&handler=Offences&steamid={alice}",   SignIn, Denied, Open,        Denied,     Open,          Open)]
    // The dashboard (with one server, that server's own pages) and its tabs
    [InlineData("GET /overview",                                                 SignIn, Denied, "to /servers/Alpha", "to /servers/Beta", "to /servers/Alpha", Open)]
    [InlineData("GET /overview?handler=Live",                                    SignIn, Denied, Open,        Open,       Open,          Open)]
    [InlineData("GET /overview?handler=Counts",                                  SignIn, Denied, Open,        Open,       Open,          Open)]
    [InlineData("GET /overview?handler=Side&server=Alpha",                       SignIn, Denied, Open,        Open,       Open,          Open)]
    [InlineData("GET /tasks",                                                    SignIn, Denied, Open,        Open,       Open,          Open)]
    [InlineData("GET /tasks?handler=Fields&kind=map",                            SignIn, Denied, Open,        Open,       Open,          Open)]
    [InlineData("GET /tasks?handler=Jobs",                                       SignIn, Denied, Open,        Open,       Open,          Open)]
    [InlineData("POST /tasks?handler=Run kind=",                                 SignIn, Denied, Open,        Open,       Open,          Open)]
    [InlineData("POST /tasks?handler=Schedule kind=",                            SignIn, Denied, Open,        Open,       Open,          Open)]
    [InlineData("POST /tasks?handler=Job id=none&act=delete",                    SignIn, Denied, Open,        Open,       Open,          Open)]
    // A server's pages: its game (generic is enough to look), and the server itself (@css/cvar, @css/rcon or @css/root)
    [InlineData("GET /servers/Alpha",                                            SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("GET /servers/Alpha?handler=Live",                               SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("GET /servers/Alpha/admin",                                      SignIn, Denied, "to /servers/Alpha", Denied, Open,      Open)]
    [InlineData("POST /servers/Alpha?handler=Command command=none",              SignIn, Denied, Open,        Denied,     Open,          Open)]
    [InlineData("POST /servers/Alpha/admin?handler=Console line=",               SignIn, Denied, "to /servers/Alpha", Denied, Open,      Open)]
    [InlineData("GET /servers/Beta",                                             SignIn, Denied, Denied,      Open,       Missing,       Open)]
    [InlineData("GET /servers/Gamma",                                            SignIn, Missing, Missing,    Missing,    Missing,       Missing)]
    // Panel admins only
    [InlineData("GET /audit",                                                    SignIn, Denied, Denied,      Denied,     Denied,        Open)]
    [InlineData("GET /audit?handler=Export&format=csv",                          SignIn, Denied, Denied,      Denied,     Denied,        Open)]
    [InlineData("GET /site",                                                     SignIn, Denied, Denied,      Denied,     Denied,        Open)]
    [InlineData("GET /site?handler=Theme",                                       SignIn, Denied, Denied,      Denied,     Denied,        Open)]
    [InlineData("GET /site?handler=Backup",                                      SignIn, Denied, Denied,      Denied,     Denied,        Open)]
    // Everyone signed in, each their own
    [InlineData("GET /profile",                                                  SignIn, Open,   Open,        Open,       Open,          Open)]
    [InlineData("GET /bell",                                                     SignIn, Open,   Open,        Open,       Open,          Open)]
    [InlineData("GET /report",                                                   SignIn, Open,   Open,        Open,       Open,          Open)]
    // Everyone
    [InlineData("GET /",                                                         Open,   Open,   Open,        Open,       Open,          Open)]
    [InlineData("GET /u/{alice}",                                                Open,   Open,   Open,        Open,       Open,          Open)]
    public async Task EachPageOpensOnlyForWhoItsFor(string request, params string[] expected)
    {
        request = request.Replace("{alice}", PanelApp.OnAlpha).Replace("{report}", Report());
        var came = new List<string>();
        foreach (string? person in People)
            came.Add(Outcome(await Send(app.As(person), request)));
        Assert.Equal(expected, came);
    }

    private string Report()
    {
        var tickets = app.Get<Tickets>();
        if (tickets.List("report", "all", "").FirstOrDefault() is { } there)
            return there.Id;
        foreach (var (server, steamId, name) in new[] { ("Beta", PanelApp.OnBeta, "Bob of Beta"), ("Alpha", PanelApp.OnAlpha, "Alice of Alpha") })
            Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "report", Server = server, SteamId = PanelApp.Player, Name = "Penny Player", TargetSteamId = steamId, TargetName = name, Text = $"Aimbot on every round of {server}." }));
        return tickets.List("report", "all", "").Single(t => t.Server == "Alpha").Id;
    }

    // The table above by hand; this one finds every handler of every page by itself, the ones added later too. On a staff page
    // each one turns away a visitor and a player, and Site settings and the audit log also turn away whoever runs one server
    [Fact]
    public async Task EveryHandlerOfAStaffPageAsksWhoItIs()
    {
        string report = Report();
        string[] everyones = ["/Profile", "/Bell", "/Report", "/Skins", "/Store"];   // Signed in is enough: each person's own
        var wrong = new List<string>();
        int asked = 0;
        foreach (var (path, page, metadata) in await PagesAsync())
        {
            if (metadata.OfType<IAllowAnonymous>().Any() || everyones.Contains(page.ViewEnginePath))
                continue;
            bool panelAdmins = page.ViewEnginePath is "/Site" or "/Audit/Index";
            string address = "/" + path.Replace("{steamId}", PanelApp.OnAlpha).Replace("{id}", report).Replace("{name}", "Alpha").Split("/{")[0];
            foreach (var handler in page.HandlerMethods!)
                foreach (string? person in panelAdmins ? People[..^1] : People[..2])
                {
                    string request = $"{handler.HttpMethod.ToUpperInvariant()} {address}?server=Alpha{(handler.Name == null ? "" : "&handler=" + handler.Name)}";
                    HttpResponseMessage answer = await Send(app.As(person), request);
                    string came = Outcome(answer);
                    // The side panel says so in its place
                    if (person != null && handler.Name == "Pane" && (await answer.Content.ReadAsStringAsync()).Contains("You can&#x27;t open this one."))
                        came = Denied;
                    if (came != (person == null ? SignIn : Denied))
                        wrong.Add($"{request} as {person ?? "a visitor"}: {came}");
                    asked++;
                }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.InRange(asked, 150, int.MaxValue);   // The pages and their handlers were found
    }

    [Theory]
    //                                                                                                     visitor player Alpha's mod  Beta's mod  Alpha's admin  panel admin
    [InlineData("moderate", "POST /moderate?server=Alpha&handler=Moderate source=server&list=players&action=kick&steamid={alice}",             false, false, true,  false, true, true)]
    [InlineData("moderate", "POST /moderate?server=Alpha&handler=Moderate source=panel&list=online&action=kick&where=Alpha&steamid={alice}",    false, false, true,  false, true, true)]
    [InlineData("moderate", "POST /moderate?server=Beta&handler=Moderate source=panel&list=online&action=kick&where=Alpha&steamid={alice}",     false, false, false, false, true, true)]
    [InlineData("moderate", "POST /moderate?server=Alpha&handler=Moderate source=panel&list=online&action=ban&where=Alpha&steamid={alice}&minutes=60", false, false, true, false, true, true)]
    [InlineData("moderate", "POST /moderate?server=Alpha&handler=Moderate source=simpleadmin&list=bans&action=ban&steamid={alice}&minutes=60&reason=x", false, false, true, false, true, true)]
    [InlineData("moderate", "POST /moderate?server=Alpha&handler=Bulk source=simpleadmin&list=bans&action=unban&steamid={alice}",               false, false, true,  false, true, true)]
    [InlineData("moderate", "POST /players/{alice}?server=Alpha&handler=Act pick=bans:ban&minutes=60&reason=x",                                 false, false, true,  false, true, true)]
    [InlineData("query",    "GET /moderate?server=Alpha&handler=List&source=simpleadmin&list=bans",                                             false, false, true,  false, true, true)]
    [InlineData("query",    "GET /moderate?server=Alpha&handler=Export&source=simpleadmin&list=bans",                                           false, false, true,  false, true, true)]

    [InlineData("change_map", "POST /servers/Alpha?handler=Command command=change_map&map=de_mirage",                                           false, false, false, false, true, true)]
    [InlineData("change_map", "POST /tasks?handler=Run kind=map&map=de_mirage&servers=Alpha",                                                   false, false, false, false, true, true)]
    [InlineData("console",  "POST /servers/Alpha/admin?handler=Console line=status",                                                            false, false, false, false, true, true)]
    [InlineData("console",  "POST /tasks?handler=Run kind=console&line=status&servers=Alpha",                                                   false, false, false, false, true, true)]
    public async Task ACommandReachesTheServerOnlyFromWhoMaySendIt(string command, string request, params bool[] expected)
    {
        request = request.Replace("{alice}", PanelApp.OnAlpha);
        var sent = new List<bool>();
        foreach (string? person in People)
        {
            (int before, int beta) = (app.Alpha.Asked(command), app.Beta.Asked(command));
            await Send(app.As(person), request);
            sent.Add(app.Alpha.Asked(command) > before);
            Assert.Equal(beta, app.Beta.Asked(command));   // Named by none of them
        }
        Assert.Equal(expected, sent);
    }

    // CS2-SimpleAdmin takes flags with commas between them, whatever was typed
    [Fact]
    public async Task ANewAdminsFlagsGoToTheServerWithCommas()
    {
        PanelApp.Person owner = app.As(PanelApp.Owner);
        Assert.Contains("placeholder=\"@css/ban,@css/kick or #mod\"", await owner.ReadAsync("/moderate?server=Alpha"));
        foreach (string typed in new[] { "@css/ban @css/kick #mod", "@css/ban,@css/kick,#mod", " @css/ban, @css/kick , #mod" })
        {
            int before = app.Alpha.Asked("moderate");
            await owner.PostAsync("/moderate?handler=Moderate&server=Alpha", $"source=server&list=admins&action=sa-addadmin&steamid={PanelApp.OnAlpha}&name=Alice&immunity=10&minutes=0&flags={Uri.EscapeDataString(typed)}");
            Assert.Equal(before + 1, app.Alpha.Asked("moderate"));
            Assert.Equal("@css/ban,@css/kick,#mod", app.Alpha.Last("moderate").Args["flags"]);
        }
    }

    // The panel's own lists, their exports and their search: each reader's servers only
    [Theory]
    [InlineData("seen", "Alice of Alpha", "Bob of Beta")]
    [InlineData("online", "Alice of Alpha", "Bob of Beta")]
    [InlineData("chat", "Hello Alpha", "Hello Beta")]
    [InlineData("reports", "Aimbot on every round of Alpha", "Aimbot on every round of Beta")]
    public async Task ListsAndExportsHoldOnlyTheReadersServers(string list, string alpha, string beta)
    {
        Report();
        var history = app.Get<History>();
        history.OnChat("Alpha", new ChatMessage { SteamId = PanelApp.OnAlpha, Name = "Alice of Alpha", Text = "Hello Alpha", At = DateTimeOffset.UtcNow });
        history.OnChat("Beta", new ChatMessage { SteamId = PanelApp.OnBeta, Name = "Bob of Beta", Text = "Hello Beta", At = DateTimeOffset.UtcNow });
        foreach (string handler in new[] { "List", "Export", "Export&format=csv" })
            foreach (string search in new[] { "", "&search=of" })
                foreach (var (person, own, reads) in new[]
                {
                    (null, "Alpha", ""), (PanelApp.Player, "Alpha", ""), (PanelApp.ModAlpha, "Alpha", alpha), (PanelApp.ModAlpha, "Beta", ""), (PanelApp.AdminAlpha, "Alpha", alpha),
                    (PanelApp.ModBeta, "Beta", beta), (PanelApp.Owner, "Alpha", alpha + "|" + beta)
                })
                {
                    if (search.Length > 0 && list == "chat" && handler != "List")
                        continue;
                    string page = await app.As(person).ReadAsync($"/moderate?server={own}&handler={handler}&source=panel&list={list}&filter={(list == "reports" ? "all" : "")}{search}");
                    foreach (string text in new[] { alpha, beta })
                        Assert.True(page.Contains(text) == (reads.Contains(text) && (search.Length == 0 || text.Contains("of") || list == "chat")), $"{handler}{search} on {own} as {person ?? "a visitor"}: \"{text}\" {(page.Contains(text) ? "shows" : "is missing")}");
                }
    }

    [Fact]
    public async Task SomeoneTakenOffThePanelAdminsLosesAccessAtOnce()
    {
        PanelApp.Person admin = app.As(PanelApp.Removed);
        Assert.Equal(Open, Outcome(await admin.GetAsync("/site")));
        Assert.Equal(Open, Outcome(await admin.GetAsync("/servers/Beta/admin")));
        app.Get<PanelStore>().Change(data => data.Admins.RemoveAll(a => a.SteamId == PanelApp.Removed));
        foreach (string page in new[] { "/site", "/audit", "/servers/Beta/admin", "/moderate", "/tasks", $"/players/{PanelApp.OnAlpha}" })
            Assert.Equal(Denied, Outcome(await admin.GetAsync(page)));
        Assert.Equal(Open, Outcome(await admin.GetAsync("/profile")));   // Still themselves
    }

    // Staff by a server's admin flags are in the audit log too, once for each sign-in and with where from. A player isn't
    [Fact]
    public async Task AStaffSignInIsInTheAuditLogOnce()
    {
        int Lines(string steamId) => app.Get<AuditLog>().Find(new AuditSearch(DateTimeOffset.UtcNow.AddMinutes(-5))).Count(e => e.What == "sign in" && e.Who.Contains(steamId) && e.Detail.StartsWith("staff, from 127.0.0."));
        int before = Lines(PanelApp.ModBeta);
        for (int signIn = 1; signIn <= 2; signIn++)
        {
            PanelApp.Person moderator = await app.SignInAsync(PanelApp.ModBeta);
            foreach (string page in new[] { "/overview", "/moderate?server=Beta", "/" })
                await moderator.GetAsync(page);
            Assert.Equal(before + signIn, Lines(PanelApp.ModBeta));
        }
        PanelApp.Person player = await app.SignInAsync(PanelApp.Player);
        await player.GetAsync("/overview");
        await player.GetAsync("/");
        Assert.Equal(0, Lines(PanelApp.Player));
        Assert.Equal(0, Lines(PanelApp.Owner));   // Written as a panel admin's, at the sign-in itself
    }

    [Fact]
    public async Task ASessionEndedElsewhereIsSignedOut()
    {
        PanelApp.Person here = await app.SignInAsync(PanelApp.ModAlpha), there = await app.SignInAsync(PanelApp.ModAlpha);
        Assert.Equal(Open, Outcome(await there.GetAsync("/tasks")));
        await here.PostAsync("/profile?handler=SignOut", "everywhere=true");
        foreach (string page in new[] { "/tasks", "/profile", "/moderate" })
            Assert.Equal(SignIn, Outcome(await there.GetAsync(page)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await there.GetAsync("/tasks?handler=Jobs", htmx: true)).StatusCode);
    }

    // A form from another site carries the cookies but not the token
    [Fact]
    public async Task APostWithoutThePagesTokenIsRefused()
    {
        int before = app.Alpha.Asked("change_map");
        Assert.Equal(HttpStatusCode.BadRequest, (await app.As(PanelApp.Owner).PostAsync("/servers/Alpha?handler=Command", "command=change_map&map=de_mirage", token: false)).StatusCode);
        Assert.Equal(before, app.Alpha.Asked("change_map"));
    }

    // Everything someone who isn't signed in can reach. If you added a page or an address and this fails, think before adding
    // it here: does everyone on the internet need it? It must not show what staff know (reports, chat, notes, IPs), must leave
    // hidden profiles out (UserPrefs.IsHidden), and must not let one visitor keep the panel or a game server busy (a rate
    // limit, and PublicData for what a server is asked). Otherwise leave it out of Program.cs's AllowAnonymous list: a page is
    // for signed-in people by default, and checks for itself whether they're staff
    [Fact]
    public async Task OnlyTheseAreOpenToVisitors()
    {
        string[] pages = ["/Bans", "/Denied", "/Error", "/Index", "/Missions", "/Modes", "/Own", "/Privacy", "/PublicLoadout", "/PublicProfile", "/Rules", "/Search", "/ServerInfo", "/Setup", "/SignIn", "/Staff", "/Stats", "/Vip", "/Widget"];
        string[] addresses = ["/agent", "/appearance", "/branding/{name}", "/connect/{name}", "/healthz", "/icons/{name}", "/lang", "/manifest.webmanifest", "/maps/{name}", "/media/{name}", "/ranks/{name}",
            "/robots.txt", "/servers", "/sitemap.xml", "/status.json", "/theme.css", "{*path}"];
        Assert.Equal(pages, (await PagesAsync()).Where(p => p.Metadata.OfType<IAllowAnonymous>().Any()).Select(p => p.Page.ViewEnginePath).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(addresses, app.Get<EndpointDataSource>().Endpoints.Where(e => e.Metadata.GetMetadata<PageActionDescriptor>() == null && e.Metadata.GetMetadata<IAllowAnonymous>() != null)
            .Cast<RouteEndpoint>().Select(e => e.RoutePattern.RawText).Distinct().Order(StringComparer.Ordinal));
    }

    // Every page with its address and what it asks of visitors, which a page only says once it's loaded
    private async Task<List<(string Path, CompiledPageActionDescriptor Page, IList<object> Metadata)>> PagesAsync()
    {
        var loader = app.Get<PageLoader>();
        var pages = new List<(string, CompiledPageActionDescriptor, IList<object>)>();
        foreach (RouteEndpoint endpoint in app.Get<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
            if (endpoint.Metadata.GetMetadata<PageActionDescriptor>() is { } page)
            {
                CompiledPageActionDescriptor loaded = await loader.LoadAsync(page, endpoint.Metadata);
                pages.Add((endpoint.RoutePattern.RawText ?? "", loaded, loaded.EndpointMetadata!));
            }
        return pages;
    }
}
