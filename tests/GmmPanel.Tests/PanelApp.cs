using System.Net;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GmmPanel.Tests;

// The real panel (Program.cs, with its own middleware, policies and pages) in the tests' process, asked over HTTP without a
// network: its own data folder, two pretend game servers (FakeServer) and one person of each kind, each signed in through
// the panel's Development sign-in. Nothing it asks the internet for (Steam, GitHub) leaves this machine.
//
// The panel sets a few things for the whole process (ServerNames.Store and the like), so tests with it run alone.
public sealed partial class PanelApp : IAsyncLifetime
{
    // The names the Development sign-in takes (DevSignIn.DemoIds)
    public const string Owner = "76561198000000000";        // A panel admin
    public const string ModAlpha = "76561198000000001";     // A moderator on Alpha: flags from that server
    public const string AdminAlpha = "76561198000000002";   // In panel.json for Alpha only
    public const string Player = "76561198000000003";
    public const string Removed = "76561198000000004";      // A panel admin until a test removes them
    public const string ModBeta = "76561198000000005";      // A moderator on Beta

    // Who has played where. Their names are what must not reach the wrong reader
    public const string OnAlpha = "76561198000000011", OnBeta = "76561198000000012";

    private const string ModeratorFlags = "@css/generic @css/kick @css/ban @css/unban @css/chat";
    // In the status's JSON, where a later name replaces FakeServer's own
    private static string Status(string steamId, string name) => $$"""
        "roster":[{"steamId":"{{steamId}}","name":"{{name}}","team":"CT"}],{{Lists}}
        """;
    private const string Lists = """
        "data":[
          {"id":"server","name":"This server","available":true,"lists":[
            {"id":"players","label":"Players","search":false,"flag":"@css/generic","filters":[],"actions":[{"id":"kick","label":"Kick","row":true,"flag":"@css/kick","fields":["steamid"]}]},
            {"id":"admins","label":"Server admins","search":true,"flag":"@css/generic","filters":[],"actions":[]}]},
          {"id":"simpleadmin","name":"CS2-SimpleAdmin","available":true,"lists":[
            {"id":"bans","label":"Bans","search":true,"flag":"@css/ban","filters":["active","all"],"actions":[
              {"id":"ban","label":"Ban","flag":"@css/ban","fields":["steamid","minutes","reason"]},{"id":"unban","label":"Unban","row":true,"flag":"@css/unban","fields":["steamid"]}]},
            {"id":"mutes","label":"Mutes & gags","search":true,"flag":"@css/chat","filters":["active","all"],"actions":[]},
            {"id":"warns","label":"Warnings","search":true,"flag":"@css/kick","filters":["active","all"],"actions":[]},
            {"id":"admins","label":"Admins","search":true,"flag":"@css/root","filters":[],"actions":[{"id":"addadmin","label":"Add admin","flag":"@css/root","fields":["steamid","name","flags","immunity","minutes"]}]}]}],
        "server":{"hostname":"Example.gg","address":"203.0.113.7:27015","port":27015},"console":{"available":true},
        "maps":[{"name":"de_dust2"},{"name":"de_mirage"}],"mode":{"name":"Casual"},"modes":[{"name":"Casual","maps":["de_dust2","de_mirage"]}]
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, Person> _people = new();
    private Factory _factory = null!;

    internal FakeServer Alpha { get; private set; } = null!;
    internal FakeServer Beta { get; private set; } = null!;
    public IServiceProvider Services => _factory.Services;
    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();
    public Person Visitor { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), $$"""
            {"admins":[{"steamId":"{{Owner}}","name":"Owner","role":"admin"},{"steamId":"{{Removed}}","name":"Removed","role":"admin"},
                       {"steamId":"{{AdminAlpha}}","name":"Alpha admin","role":"admin","servers":["Alpha"]}],
             "servers":[{"name":"Alpha","tokenHash":"hash"},{"name":"Beta","tokenHash":"hash"}],
             "rules":"## General\nNo cheating",
             "integrations":{"feature:skins":true,"feature:store":true,"feature:vip":true,"feature:ranks":true,"feature:staff":true} }
            """);
        _factory = new Factory(_dir);
        Visitor = From("127.0.0.20");

        var registry = Get<AgentRegistry>();
        Alpha = new FakeServer(registry, "Alpha", command => Answer(command, ModAlpha, "Alpha"), Status(OnAlpha, "Alice of Alpha"));
        Beta = new FakeServer(registry, "Beta", command => Answer(command, ModBeta, "Beta"), Status(OnBeta, "Bob of Beta"));
        var history = Get<History>();
        history.OnStatus("Alpha", Playing((OnAlpha, "Alice of Alpha"), (Player, "Penny Player")));
        history.OnStatus("Beta", Playing((OnBeta, "Bob of Beta")));

        foreach (string steamId in new[] { Owner, ModAlpha, AdminAlpha, Player, Removed, ModBeta })
            _people[steamId] = await SignInAsync(steamId);
    }

    public Person As(string? steamId) => steamId == null ? Visitor : _people[steamId];

    // Someone whose browser was never here
    public Person Stranger(string? steamId = null) => From($"127.0.0.{Interlocked.Increment(ref _address)}", steamId);
    public Person From(string address, string? steamId = null) => new(this, steamId, _factory.Client(address));

    // A new sign-in, in a browser of its own
    public async Task<Person> SignInAsync(string steamId)
    {
        Person person = Stranger(steamId);
        HttpResponseMessage done = await person.PostAsync("/signin?handler=Dev", $"steamId={steamId}");
        Assert.Equal("/", done.Headers.Location?.OriginalString);
        return person;
    }
    private int _address = 30;

    // Someone who signed in that long ago, in a browser of their own (StepUp: Site settings asks for a newer one after an hour)
    public Person SignedIn(string steamId, TimeSpan ago)
    {
        const string Scheme = Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme;
        var options = Get<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get(Scheme);
        var properties = new Microsoft.AspNetCore.Authentication.AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1) };
        StepUp.Stamp(properties, DateTimeOffset.UtcNow - ago);
        properties.Items[Sessions.Key] = Get<Sessions>().Start(steamId, "Example browser");
        string name = Get<PanelStore>().FindAdmin(steamId)?.Name ?? steamId;
        var ticket = new Microsoft.AspNetCore.Authentication.AuthenticationTicket(PanelUser.Principal(steamId, name, Roles.Player, Scheme), properties, Scheme);
        return new Person(this, steamId, _factory.Client($"127.0.0.{Interlocked.Increment(ref _address)}", $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}"));
    }

    // A game server connecting for real, with a new token of its own; the panel's welcome is read
    public async Task<System.Net.WebSockets.WebSocket> ConnectAsync(string server, string? says = null)
    {
        string token = Get<PanelStore>().NewServerToken(server);
        var client = _factory.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + token;
        var socket = await client.ConnectAsync(new Uri("ws://localhost/agent"), CancellationToken.None);
        await SendAsync(socket, $$"""{"type":"hello","protocol":1,"server":"{{says ?? server}}","gmmVersion":"2.7.0","cssVersion":"1.0.378"}""");
        Assert.Contains("\"welcome\"", await AgentConnection.ReceiveTextAsync(socket, CancellationToken.None));
        return socket;
    }

    public static Task SendAsync(System.Net.WebSockets.WebSocket socket, string message) =>
        socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(message), System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);

    public static StatusSnapshot Playing(params (string SteamId, string Name)[] players) => new()
    {
        Players = players.Length, MaxPlayers = 10, Map = new() { Name = "de_dust2" },
        Roster = players.Select(p => new RosterEntry { SteamId = p.SteamId, Name = p.Name, Team = "CT" }).ToList()
    };

    // What a server says: its moderator's flags, and for a list one row that names the server
    private static ResultMessage Answer(CommandMessage command, string moderator, string server) => command.Name switch
    {
        "whois" => FakeServer.Rows(new Dictionary<string, string?>
        {
            ["flags"] = command.Args["steamid"] == moderator ? ModeratorFlags : "", ["groups"] = "", ["immunity"] = command.Args["steamid"] == moderator ? "10" : "0"
        }),
        "query" => new ResultMessage
        {
            Ok = true,
            Data = new DataPage
            {
                Columns = { new DataColumn { Key = "name", Label = "Name" }, new DataColumn { Key = "steamid", Label = "SteamID", Kind = "steamid" }, new DataColumn { Key = "reason", Label = "Reason" } },
                Rows = { new() { ["name"] = "Someone", ["steamid"] = "76561198000000099", ["reason"] = $"{command.Args["list"]} of {server}" } }, Total = 1
            }
        },
        _ => new ResultMessage { Ok = true, Message = "Done." }
    };

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        ServerNames.Store = null;
        PanelTime.Store = null;
        PanelPermissions.Store = null;
        await Task.Run(() => TestFolder.Delete(_dir));   // On a thread of its own: this one may be the panel's, which lets go of its folder last
    }

    // Someone's browser: its cookies, its own address (the limits count by address), and no following of redirects
    public sealed partial class Person(PanelApp app, string? steamId, HttpClient http)
    {
        private string? _token;
        public PanelApp App => app;
        public string? SteamId => steamId;

        public Task<HttpResponseMessage> GetAsync(string url, bool htmx = false)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (htmx)
                request.Headers.Add("HX-Request", "true");
            return http.SendAsync(request);
        }

        public async Task<string> ReadAsync(string url) => WebUtility.HtmlDecode(await (await GetAsync(url)).Content.ReadAsStringAsync());

        // form: "a=1&b=2". With the page's own antiforgery token, unless token says not to
        public Task<HttpResponseMessage> PostAsync(string url, string form = "", bool token = true) =>
            PostAsync(url, new StringContent(form, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded"), token);

        // With files: a MultipartFormDataContent
        public async Task<HttpResponseMessage> PostAsync(string url, HttpContent form, bool token = true)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
            if (token)
                request.Headers.Add("RequestVerificationToken", await TokenAsync());
            HttpResponseMessage answer = await http.SendAsync(request);
            if (url.StartsWith("/signin", StringComparison.Ordinal))
                _token = null;   // Signed in: the next one is theirs
            return answer;
        }

        public Task<HttpResponseMessage> PostJsonAsync(string url, string json) =>
            http.PostAsync(url, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        private async Task<string> TokenAsync() => _token ??= Token().Match(await (await http.GetAsync("/privacy")).Content.ReadAsStringAsync()).Groups[1].Value;

        [GeneratedRegex("""<meta name="request-token" content="([^"]+)">""")]
        private static partial Regex Token();
    }

    private sealed class Factory(string data) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Panel:DataDirectory", data);
            builder.UseSetting("Panel:DevSignInAs", Owner);
            // Errors only: the test server has no body limits to apply, and says so for every form
            builder.UseSetting("Logging:LogLevel:Default", "Error");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Error");
            builder.ConfigureLogging(logging => logging.ClearProviders().AddConsole());   // Not Windows' event log
            builder.ConfigureTestServices(services =>
            {
                services.AddTransient<IStartupFilter, FromAddress>();
                services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => new NoInternet()));
            });
        }

        // A browser at an address: one of this machine's (127.0.0.x) where the Development sign-in is used. cookie: one it
        // has already
        public HttpClient Client(string address, string? cookie = null)
        {
            CookieContainer cookies = new();
            if (cookie != null)
                cookies.SetCookies(Server.BaseAddress, cookie);
            HttpClient client = CreateDefaultClient(ClientOptions.BaseAddress, new Microsoft.AspNetCore.Mvc.Testing.Handlers.CookieContainerHandler(cookies));
            client.DefaultRequestHeaders.Add(FromAddress.Header, address);
            return client;
        }
    }

    // The test server has no connection, so the address comes in a header
    private sealed class FromAddress : IStartupFilter
    {
        public const string Header = "X-Test-Address";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, go) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[Header], out IPAddress? address))
                    context.Connection.RemoteIpAddress = address;
                return go(context);
            });
            next(app);
        };
    }

    private sealed class NoInternet : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
    }
}
