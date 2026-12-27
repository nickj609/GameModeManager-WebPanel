using System.Security.Claims;
using System.Text.Json;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Pages;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The panel's own checks on who may run what, and when a fresh Steam sign-in is needed
public class SecurityTests : IDisposable
{
    private const string Owner = "76561198000000000", Limited = "76561198000000001", Player = "76561198000000002";
    private readonly string _data = Path.Combine(Path.GetTempPath(), "gmmpanel-tests-" + Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;

    public SecurityTests()
    {
        // An owner for every server, and a panel admin limited to Production
        var data = new PanelData();
        data.Admins.Add(new AdminEntry { SteamId = Owner, Name = "Owner" });
        data.Admins.Add(new AdminEntry { SteamId = Limited, Name = "Limited", Servers = { "Production" } });
        Directory.CreateDirectory(_data);
        File.WriteAllText(Path.Combine(_data, "panel.json"), JsonSerializer.Serialize(data, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        _store = new PanelStore(_data);
    }

    public void Dispose() => TestFolder.Delete(_data);

    private PanelUser User(string steamId) => PanelUser.ForTask(steamId, steamId, _store);

    private static Dictionary<string, string> Line(string line) => new() { ["line"] = line };

    // A request with the panel's cookie: signed in as steamId that long ago, or not signed in (null). setup: the wizard's state
    private static HttpContext Request(string? steamId, TimeSpan ago = default, SetupState? setup = null)
    {
        AuthenticateResult result = AuthenticateResult.NoResult();
        if (steamId != null)
        {
            var properties = new AuthenticationProperties();
            StepUp.Stamp(properties, DateTimeOffset.UtcNow - ago);
            ClaimsPrincipal principal = PanelUser.Principal(steamId, "Someone", Roles.Player, CookieAuthenticationDefaults.AuthenticationScheme);
            result = AuthenticateResult.Success(new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme));
        }
        var collection = new ServiceCollection().AddSingleton<IAuthenticationService>(new FakeAuthentication(result));
        if (setup != null)
            collection.AddSingleton(setup);
        return new DefaultHttpContext { RequestServices = collection.BuildServiceProvider() };
    }

    private static SetupState Setup(PanelStore store) => new(store, NullLogger<SetupState>.Instance, new EphemeralDataProtectionProvider());

    // A POST to /setup through StepUp's filter: whether the handler ran, and what the filter answered instead
    private static async Task<(bool Ran, IActionResult? Result)> PostThroughStepUp(HttpContext http)
    {
        http.Request.Method = "POST";
        http.Request.Path = "/setup";
        var page = new PageContext(new ActionContext(http, new RouteData(), new CompiledPageActionDescriptor()));
        var context = new PageHandlerExecutingContext(page, Array.Empty<IFilterMetadata>(), null, new Dictionary<string, object?>(), new object());
        bool ran = false;
        await new StepUpAttribute().OnPageHandlerExecutionAsync(context, () =>
        {
            ran = true;
            return Task.FromResult<PageHandlerExecutedContext>(null!);
        });
        return (ran, context.Result);
    }

    // A request for the development sign-in: from this machine to host, in that environment, with Panel:DevSignInAs set to Owner
    private static HttpContext DevRequest(string host, string environment = "Development", string from = "127.0.0.1")
    {
        IConfiguration settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Panel:DevSignInAs"] = Owner }).Build();
        var services = new ServiceCollection()
            .AddSingleton(settings)
            .AddSingleton<IWebHostEnvironment>(new FakeEnvironment { EnvironmentName = environment })
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(from);
        http.Request.Host = new HostString(host);
        return http;
    }

    private sealed class FakeEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "gmmpanel";
        public string WebRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    // Only addressed to this machine (a site that points its own name at 127.0.0.1 can't use it), never through a proxy,
    // and only as Panel:DevSignInAs or a demo account
    [Theory]
    [InlineData("127.0.0.1:5085", true)]
    [InlineData("localhost:5085", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("[::1]:5085", true)]
    [InlineData("panel.example.gg", false)]
    [InlineData("panel.example.gg:5085", false)]
    [InlineData("localhost.example.gg", false)]
    [InlineData("10.0.0.5:5085", false)]
    public void DevSignInOnlyAddressedToThisMachine(string host, bool allowed) =>
        Assert.Equal(allowed ? Owner : null, DevSignIn.SteamId(DevRequest(host)));

    [Fact]
    public void DevSignInOnlyInDevelopmentFromThisMachine()
    {
        Assert.Null(DevSignIn.SteamId(DevRequest("127.0.0.1:5085", environment: "Production")));
        Assert.Null(DevSignIn.SteamId(DevRequest("127.0.0.1:5085", from: "192.168.1.20")));
        HttpContext proxied = DevRequest("127.0.0.1:5085");
        proxied.Request.Headers["CF-Connecting-IP"] = "203.0.113.9";
        Assert.Null(DevSignIn.SteamId(proxied));
    }

    [Theory]
    [InlineData(null, Owner)]
    [InlineData("", Owner)]
    [InlineData(Owner, Owner)]
    [InlineData("76561198000000003", "76561198000000003")]
    [InlineData("76561198000000005", "76561198000000005")]
    [InlineData("76561198000000006", null)]
    [InlineData("76561197960287930", null)]
    [InlineData("anything", null)]
    public void DevSignInTakesOnlyTheConfiguredOrDemoAccounts(string? typed, string? expected)
    {
        Assert.Equal(expected, DevSignIn.Pick(DevRequest("127.0.0.1:5085"), typed));
        Assert.Null(DevSignIn.Pick(DevRequest("panel.example.gg"), typed));
    }

    // A signed-in page and any export are never kept by a cache; public pages and files that say how they're cached keep it
    [Theory]
    [InlineData(true, null, null, "no-store, private")]
    [InlineData(false, null, null, "")]
    [InlineData(true, "public, max-age=31536000, immutable", null, "public, max-age=31536000, immutable")]
    [InlineData(false, "public, max-age=86400", "attachment; filename=audit.csv", "no-store, private")]
    [InlineData(true, null, "attachment; filename=bans.json", "no-store, private")]
    [InlineData(false, null, "inline", "")]
    public void SignedInPagesAndExportsAreNotCached(bool signedIn, string? cacheControl, string? disposition, string expected)
    {
        var http = new DefaultHttpContext();
        if (signedIn)
            http.User = PanelUser.Principal(Owner, "Owner", Roles.Player, CookieAuthenticationDefaults.AuthenticationScheme);
        if (cacheControl != null)
            http.Response.Headers.CacheControl = cacheControl;
        if (disposition != null)
            http.Response.Headers.ContentDisposition = disposition;
        SecurityHeaders.NoStore(http);
        Assert.Equal(expected, http.Response.Headers.CacheControl.ToString());
    }

    // Steam's profile page, counted: answers after the test lets it
    private sealed class FakeSteam : HttpMessageHandler
    {
        public int Asked;
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Asked);
            await Release.Task;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("<profile><steamID><![CDATA[Someone]]></steamID><avatarMedium><![CDATA[https://avatars.steamstatic.com/abc_medium.jpg]]></avatarMedium></profile>")
            };
        }
    }

    private static SteamProfile Profiles(FakeSteam steam, Func<string, bool> known) =>
        new(new HttpClient(steam), new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 }), known, new SteamProfile.Questions());

    // Many pages wanting the same picture at once ask Steam once, and the shared cache's size limit takes the entries
    [Fact]
    public async Task OneQuestionPerProfileAtATime()
    {
        var steam = new FakeSteam();
        SteamProfile profiles = Profiles(steam, _ => true);
        Task<string?>[] asking = Enumerable.Range(0, 20).Select(_ => profiles.AvatarAsync(Player)).ToArray();
        steam.Release.SetResult();
        string?[] answers = await Task.WhenAll(asking);
        Assert.Equal(1, steam.Asked);
        Assert.All(answers, url => Assert.Equal("https://avatars.steamstatic.com/abc_medium.jpg", url));
        Assert.Equal("Someone", profiles.KnownName(Player));
        Assert.Equal("Someone", await profiles.NameAsync(Player));
        Assert.Equal(1, steam.Asked);
    }

    // Anyone can open /u/<any SteamID>: profiles the panel hasn't seen share an allowance, and past it Steam isn't asked
    [Fact]
    public async Task UnknownProfilesShareAnAllowance()
    {
        var steam = new FakeSteam();
        steam.Release.SetResult();
        SteamProfile profiles = Profiles(steam, steamId => steamId == Player);
        for (int n = 0; n < SteamProfile.Questions.UnknownPerMinute + 10; n++)
            await profiles.AvatarAsync((76561197960265728L + n).ToString());
        Assert.Equal(SteamProfile.Questions.UnknownPerMinute, steam.Asked);
        Assert.NotNull(await profiles.AvatarAsync(Player));
        Assert.Equal("Someone", await profiles.NameAsync("76561197960265727"));   // Signing in doesn't wait on it
        Assert.Equal(SteamProfile.Questions.UnknownPerMinute + 2, steam.Asked);
    }

    // Setup's add-a-server step makes a server token and saves the agent address: a fresh sign-in, as Site settings
    [Fact]
    public async Task SetupNeedsAFreshSignIn()
    {
        Assert.NotNull(typeof(SetupModel).GetCustomAttributes(typeof(StepUpAttribute), false).SingleOrDefault());
        var (ran, result) = await PostThroughStepUp(Request(Owner, TimeSpan.FromHours(2), Setup(_store)));
        Assert.False(ran);
        Assert.Equal("/signin?ReturnUrl=%2Fsetup", Assert.IsType<LocalRedirectResult>(result).Url);
        HttpContext htmx = Request(Owner, TimeSpan.FromHours(2), Setup(_store));
        htmx.Request.Headers["HX-Request"] = "true";
        (ran, result) = await PostThroughStepUp(htmx);
        Assert.False(ran);
        Assert.IsType<NoContentResult>(result);
        Assert.Equal("/signin?ReturnUrl=%2Fsetup", htmx.Response.Headers["HX-Redirect"].ToString());
        Assert.True((await PostThroughStepUp(Request(Owner, TimeSpan.FromMinutes(5), Setup(_store)))).Ran);
    }

    // Before the first panel admin nobody is signed in yet: the setup code and the Steam step still go through
    [Fact]
    public async Task FirstRunSetupGoesThroughStepUp()
    {
        string empty = Path.Combine(Path.GetTempPath(), "gmmpanel-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            SetupState firstRun = Setup(new PanelStore(empty));
            Assert.True(firstRun.Needed);
            Assert.True((await PostThroughStepUp(Request(null, setup: firstRun))).Ran);
            Assert.False((await PostThroughStepUp(Request(null, setup: Setup(_store)))).Ran);
        }
        finally
        {
            TestFolder.Delete(empty);
        }
    }

    private sealed class FakeAuthentication(AuthenticateResult result) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => Task.FromResult(result);
        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }

    [Fact]
    public async Task ProofOnlyForASignInFromTheLastHour()
    {
        StepUp.Proof? fresh = await StepUp.Proof.OfAsync(Request(Owner, TimeSpan.FromMinutes(5)));
        Assert.NotNull(fresh);
        Assert.Equal(Owner, fresh.SteamId);
        Assert.False(fresh.Scheduled);
        Assert.Null(await StepUp.Proof.OfAsync(Request(Owner, TimeSpan.FromHours(2))));
        Assert.Null(await StepUp.Proof.OfAsync(Request(null)));
        Assert.False(await StepUp.FreshAsync(Request(Owner, TimeSpan.FromHours(2))));
    }

    [Fact]
    public async Task ConsoleLineNeedsTheSendersOwnFreshSignIn()
    {
        var restart = Line("mp_restartgame 1");
        Assert.NotNull(CommandService.SignInProblem(User(Owner), "Production", "console", restart, null));
        Assert.Null(CommandService.SignInProblem(User(Owner), "Production", "console", restart, await StepUp.Proof.OfAsync(Request(Owner))));
        // Someone else's sign-in proves nothing for this person
        Assert.NotNull(CommandService.SignInProblem(User(Owner), "Production", "console", restart, await StepUp.Proof.OfAsync(Request(Player))));
    }

    [Fact]
    public void ScheduledConsoleLineOnlyFromAPanelAdminOfThatServer()
    {
        var restart = Line("mp_restartgame 1");
        Assert.Null(CommandService.SignInProblem(User(Owner), "Test", "console", restart, StepUp.Proof.ForTask(User(Owner))));
        Assert.Null(CommandService.SignInProblem(User(Limited), "Production", "console", restart, StepUp.Proof.ForTask(User(Limited))));
        Assert.NotNull(CommandService.SignInProblem(User(Limited), "Test", "console", restart, StepUp.Proof.ForTask(User(Limited))));
        Assert.NotNull(CommandService.SignInProblem(User(Player), "Production", "console", restart, StepUp.Proof.ForTask(User(Player))));
    }

    // Plugins and the admin lists hand out control of the server, as the console does: the sender's own sign-in from the last
    // hour, never someone else's, and never a scheduled run's (nothing schedules them)
    [Theory]
    [InlineData("plugin", "", "")]
    [InlineData("moderate", "simpleadmin", "admins")]
    [InlineData("moderate", "simpleadmin", "groups")]
    [InlineData("moderate", "server", "admins")]
    public async Task PluginsAndAdminListsNeedTheSendersFreshSignIn(string name, string source, string list)
    {
        var args = new Dictionary<string, string> { ["source"] = source, ["list"] = list, ["action"] = "addadmin", ["plugin"] = "MatchZy" };
        Assert.NotNull(CommandService.SignInProblem(User(Owner), "Production", name, args, null));
        Assert.NotNull(CommandService.SignInProblem(User(Owner), "Production", name, args, await StepUp.Proof.OfAsync(Request(Owner, TimeSpan.FromHours(2)))));
        Assert.NotNull(CommandService.SignInProblem(User(Owner), "Production", name, args, await StepUp.Proof.OfAsync(Request(Player))));
        Assert.NotNull(CommandService.SignInProblem(User(Owner), "Production", name, args, StepUp.Proof.ForTask(User(Owner))));
        Assert.Null(CommandService.SignInProblem(User(Owner), "Production", name, args, await StepUp.Proof.OfAsync(Request(Owner))));
    }

    [Fact]
    public void BansAndSettingsNeedNoFreshSignIn()
    {
        Assert.Null(CommandService.SignInProblem(User(Limited), "Production", "moderate", new() { ["source"] = "simpleadmin", ["list"] = "bans", ["action"] = "ban" }, null));
        Assert.Null(CommandService.SignInProblem(User(Limited), "Production", "query", new() { ["source"] = "simpleadmin", ["list"] = "admins" }, null));
        Assert.Null(CommandService.SignInProblem(User(Limited), "Production", "set_hostname", new() { ["value"] = "Example.gg" }, null));
    }

    // A staff member with @css/root (not a panel admin) at immunity 50
    private static Access Staff(int immunity, bool panelAdmin = false) =>
        new(true, panelAdmin, new HashSet<string> { Flags.Root }, new List<string>(), immunity);

    private static readonly Dictionary<string, CommandService.AdminGroup> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#owner"] = new(100, new[] { "@css/root" }),
        ["#console"] = new(0, new[] { "@css/rcon", "@css/generic" }),
        ["#senior"] = new(80, new[] { "@css/ban", "@css/kick" }),
        ["#mod"] = new(10, new[] { "@css/kick" })
    };

    private static Dictionary<string, string> AddAdmin(string flags, string immunity = "0") =>
        new() { ["source"] = "simpleadmin", ["list"] = "admins", ["action"] = "addadmin", ["steamid"] = Player, ["name"] = "Someone", ["flags"] = flags, ["immunity"] = immunity, ["minutes"] = "0" };

    // Only panel admins give the console or everything, named or through a group that has them
    [Theory]
    [InlineData("@css/root")]
    [InlineData("@css/kick,@CSS/RCON")]
    [InlineData("@css/kick #owner")]
    [InlineData("#console")]
    public void OnlyPanelAdminsGiveRootOrRcon(string flags)
    {
        Assert.NotNull(CommandService.GrantProblem(Staff(100), AddAdmin(flags), Groups));
        Assert.Null(CommandService.GrantProblem(Staff(0, panelAdmin: true), AddAdmin(flags), Groups));
        Assert.Null(CommandService.GrantProblem(Staff(100), AddAdmin("@css/kick #mod"), Groups));
    }

    [Theory]
    [InlineData("51", false)]
    [InlineData("50", true)]
    [InlineData("0", true)]
    public void ImmunityUpToTheSendersOwn(string immunity, bool allowed)
    {
        Assert.Equal(allowed, CommandService.GrantProblem(Staff(50), AddAdmin("@css/kick", immunity), Groups) == null);
        var group = new Dictionary<string, string> { ["source"] = "simpleadmin", ["list"] = "groups", ["action"] = "addgroup", ["group"] = "helper", ["flags"] = "@css/kick", ["immunity"] = immunity };
        Assert.Equal(allowed, CommandService.GrantProblem(Staff(50), group, Groups) == null);
    }

    // A group above the sender's immunity can't be given or removed; with root it can't be removed either; and when the server
    // can't list its groups, nothing that names one goes through
    [Fact]
    public void GroupsAboveTheSenderStayTheirs()
    {
        Assert.NotNull(CommandService.GrantProblem(Staff(50), AddAdmin("#senior"), Groups));
        Assert.Null(CommandService.GrantProblem(Staff(80), AddAdmin("#senior"), Groups));
        Assert.NotNull(CommandService.GrantProblem(Staff(50), new() { ["list"] = "groups", ["action"] = "removegroup", ["group"] = "senior" }, Groups));
        Assert.NotNull(CommandService.GrantProblem(Staff(100), new() { ["list"] = "groups", ["action"] = "removegroup", ["group"] = "#owner" }, Groups));
        Assert.Null(CommandService.GrantProblem(Staff(50), new() { ["list"] = "groups", ["action"] = "removegroup", ["group"] = "mod" }, Groups));
        Assert.NotNull(CommandService.GrantProblem(Staff(50), AddAdmin("#mod"), null));
        Assert.Null(CommandService.GrantProblem(Staff(50), AddAdmin("@css/kick"), null));
        Assert.Equal(new[] { "#mod", "#helper" }, CommandService.NamedGroups(new() { ["flags"] = "@css/kick #mod", ["group"] = "helper" }));
    }

    // Kicking, banning, or changing or removing an admin: not one with a higher immunity, and not when the server can't say
    [Fact]
    public void NobodyActsOnAHigherAdmin()
    {
        Assert.NotNull(CommandService.ImmunityProblem(60, Staff(50)));
        Assert.Null(CommandService.ImmunityProblem(50, Staff(50)));
        Assert.Null(CommandService.ImmunityProblem(0, Staff(50)));
        Assert.NotNull(CommandService.ImmunityProblem(null, Staff(50)));
        Assert.Null(CommandService.ImmunityProblem(99, Staff(0, panelAdmin: true)));
    }

    // The person reads a refusal in their language; the audit log keeps it in English
    [Fact]
    public void RefusalsAreLoggedInEnglish()
    {
        Lang.Current = "de";
        try
        {
            CommandService.Outcome refused = CommandService.Refused(() => Lang.T("The server isn't connected."));
            Assert.Equal("The server isn't connected.", refused.Logged);
            Assert.Equal("Der Server ist nicht verbunden.", refused.Result.Message);
            CommandService.Outcome? flag = CommandService.Refusal(() => Lang.F("You need the {0} admin flag on {1} for that.", "@css/ban", "Production"));
            Assert.Equal("You need the @css/ban admin flag on Production for that.", flag?.Logged);
            Assert.Equal("Dafür brauchst du das Admin-Recht @css/ban auf Production.", flag?.Result.Message);
            CommandService.Outcome? stale = CommandService.Refusal(() => CommandService.SignInProblem(User(Owner), "Production", "console", Line("status"), null));
            Assert.Equal("Not sent. Sign in again to use the console.", stale?.Logged);
            Assert.Null(CommandService.Refusal(() => null));
        }
        finally
        {
            Lang.Current = "en";
        }
    }

    [Theory]
    [InlineData("tv_password secret")]
    [InlineData("echo hi;TV_PASSWORD secret")]
    [InlineData("tv_relaypassword x")]
    [InlineData("sv_password x")]
    [InlineData("alias x \"rcon_password y\"")]
    [InlineData("echo xrcon_passwordx")]
    public void ConsoleKeepsThePasswordsOut(string line)
    {
        var status = new StatusSnapshot { Console = new ConsoleInfo { Available = true } };
        Assert.NotNull(CommandCatalog.Check("console", status, Line(line)));
        Assert.Null(CommandCatalog.Check("console", status, Line("status")));
    }

    [Fact]
    public void ChatLineNeedsNoFreshSignIn()
    {
        Assert.Null(CommandService.SignInProblem(User(Player), "Production", "console", Line("say Server restarts in 5 minutes"), null));
        Assert.NotNull(CommandService.SignInProblem(User(Player), "Production", "console", Line("say hi; quit"), null));
    }

    [Theory]
    [InlineData("say hello", true)]
    [InlineData("say hi; rcon_password x", false)]
    [InlineData("say \"hi\" quit", false)]
    [InlineData("say a\\b", false)]
    [InlineData("say hi\nquit", false)]
    [InlineData("say \u0007", false)]
    [InlineData("say ", false)]
    [InlineData(" say hi", false)]
    [InlineData("Say hi", false)]
    [InlineData("echo hi", false)]
    public void ChatLineRunsNothingElse(string line, bool chat) => Assert.Equal(chat, CommandCatalog.IsChatLine(line));

    [Fact]
    public void ChatLineUpToMaxMessage()
    {
        Assert.True(CommandCatalog.IsChatLine("say " + new string('a', CommandCatalog.MaxMessage)));
        Assert.False(CommandCatalog.IsChatLine("say " + new string('a', CommandCatalog.MaxMessage + 1)));
    }

    [Fact]
    public async Task CommandHandlerRefusesConsole()
    {
        var page = new ServerModel(null!, null!, null!);
        Assert.IsType<BadRequestResult>(await page.OnPostCommandAsync("console"));
    }

    [Theory]
    [InlineData("hello", null)]
    [InlineData("a\\b", "backslashes")]
    [InlineData("a\u0001b", "line breaks")]
    [InlineData("a;b", "semicolons")]
    [InlineData("a\"b", "quotes")]
    public void SayTaskTextIsOneChatLine(string text, string? problem)
    {
        string? found = TaskKinds.Problem(TaskKinds.Find("say")!, new() { ["text"] = text });
        if (problem == null)
            Assert.Null(found);
        else
            Assert.Contains(problem, found);
    }

    [Fact]
    public void OnlyARealCommandIsAConsoleTask()
    {
        Assert.False(TaskKinds.IsConsole(TaskKinds.Find("say")!, new() { ["text"] = "hello" }));
        Assert.False(TaskKinds.IsConsole(TaskKinds.Find("console")!, new() { ["line"] = "say hello" }));
        Assert.True(TaskKinds.IsConsole(TaskKinds.Find("console")!, new() { ["line"] = "mp_restartgame 1" }));
        Assert.False(TaskKinds.IsConsole(TaskKinds.Find("mode")!, new() { ["mode"] = "casual" }));
    }

    [Fact]
    public async Task BackupNeedsFreshSignIn()
    {
        var page = new SiteModel(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!)
        {
            PageContext = new PageContext { HttpContext = Request(Owner, TimeSpan.FromHours(2)) }
        };
        var result = Assert.IsType<LocalRedirectResult>(await page.OnGetBackupAsync(history: false, media: false, secrets: true));
        Assert.Equal("/signin?ReturnUrl=%2Fsite%23backup", result.Url);
    }

    [Theory]
    [InlineData("end_round")]
    [InlineData("restart_match")]
    public void FollowUpKeepsTheRoundsFlag(string command)
    {
        var status = new StatusSnapshot();
        status.Rounds.Flag = Flags.Root;
        status.Rounds.CanEndRound = true;
        Assert.Equal(new[] { Flags.Root, Flags.Cvar }, CommandFlags.All(command, status, new() { ["settings"] = "Cheats" }));
        Assert.Equal(new[] { Flags.Root }, CommandFlags.All(command, status, new()));
        Assert.NotNull(CommandCatalog.Check(command, status, new() { ["settings"] = " " }));
        Assert.Null(CommandCatalog.Check(command, status, new() { ["settings"] = "Cheats" }));
        Assert.Null(CommandCatalog.Check(command, status, new()));
    }

    [Theory]
    [InlineData("76561198000000000")]
    [InlineData("76561197960265727")]
    [InlineData("7656119800000000")]
    [InlineData("7656119800000000x")]
    public void CatalogSteamIdIsHistorys(string value) => Assert.Equal(History.IsSteamId(value), CommandCatalog.IsSteamId(value));

    [Fact]
    public void ConsoleTabSaysHowToTurnItOn()
    {
        string off = ServerModel.ConsoleHelp(new ConsoleInfo { Reason = "The console is turned off in GameModeManager's config (Panel.Console)." }).Value!;
        Assert.Contains("<code>&quot;Console&quot;: true</code>", off);
        Assert.Contains("<code>-usercon</code>", off);
        string rcon = ServerModel.ConsoleHelp(new ConsoleInfo { Reason = "RCON isn't set up on this server: start it with -usercon and set rcon_password." }).Value!;
        Assert.Contains("<code>rcon_password</code>", rcon);
        Assert.DoesNotContain("Console&quot;", rcon);
        Assert.Equal("Can&#39;t reach &lt;RCON&gt;", ServerModel.ConsoleHelp(new ConsoleInfo { Reason = "Can't reach <RCON>" }).Value);
        Assert.Equal("The console isn&#39;t available on this server.", ServerModel.ConsoleHelp(new ConsoleInfo()).Value);
    }

    [Fact]
    public void PanelBlockKeepsTheConsoleOffUnlessItsOn()
    {
        Assert.Contains("\"Console\": false", GmmSettings.PanelBlock("wss://panel.example.com/agent", "Production"));
        Assert.Contains("\"Console\": true", GmmSettings.PanelBlock("wss://panel.example.com/agent", "Production", console: true));
        Assert.False(GmmSettings.ConsoleOn(null));
        Assert.False(GmmSettings.ConsoleOn(new StatusSnapshot { Console = new() { Reason = "The console is turned off in GameModeManager's config (Panel.Console)." } }));
        Assert.True(GmmSettings.ConsoleOn(new StatusSnapshot { Console = new() { Reason = "RCON isn't set up on this server: start it with -usercon and set rcon_password." } }));
        Assert.True(GmmSettings.ConsoleOn(new StatusSnapshot { Console = new() { Available = true } }));
    }
}
