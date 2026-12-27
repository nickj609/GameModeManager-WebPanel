using System.IO.Compression;
using System.Reflection;
using System.Threading.RateLimiting;
using AspNet.Security.OpenId.Steam;
using GmmPanel;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

// gmmpanel admin ... / gmmpanel token ... / gmmpanel server ... / gmmpanel player ...: change what's kept and exit
if (args.Length > 0 && Cli.Handles(args[0]))
    return Cli.Run(args);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
var panel = builder.Configuration.GetSection("Panel");

var store = new PanelStore(Cli.DataDirectory(builder.Configuration));
builder.Services.AddSingleton(store);
// Display names and page names for code without the store at hand; set here once, so a test's own store never changes them
ServerNames.Store = store;
PanelTime.Store = store;   // The panel's time zone, from Site settings
// The panel's own log files (data/logs, one a day), next to the console; kept Retention.LogDays
FileLog.AddTo(builder.Logging, store.DataDirectory);
FileLog.CleanConsole(builder.Logging);

// Sign-in cookies stay valid across restarts: the keys live in the data folder (protected by Windows itself on Windows)
var keys = builder.Services.AddDataProtection()
    .SetApplicationName("gmmpanel")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(store.DataDirectory, "keys")));
if (OperatingSystem.IsWindows())
    keys.ProtectKeysWithDpapi();
builder.Services.AddSingleton<AuditLog>();
builder.Services.AddSingleton<AgentRegistry>();
builder.Services.AddSingleton<AgentHub>();
// A visitor who stopped reading a page, or sends half a request, held up a stop for the default 30 seconds. With what waits
// for Discord after it (3 s), it stays inside the 10 Docker gives
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(5));
builder.Services.AddSingleton<CommandService>();
builder.Services.AddSingleton<Backgrounds>();
// Shared by Access (rights), SteamProfile (pictures and names) and the home page; visitors pick some of its keys (/u/<id>),
// so it has a size: every entry counts 1, and past the limit the oldest and least needed go first
builder.Services.AddMemoryCache(options => options.SizeLimit = 50_000);
builder.Services.AddSingleton<AccessService>();
builder.Services.AddSingleton<Health>();
builder.Services.AddSingleton<SetupState>();
builder.Services.AddSingleton<PublicData>();
builder.Services.AddSingleton<Skins>();
builder.Services.AddSingleton<Stores>();
builder.Services.AddSingleton<Vips>();
builder.Services.AddSingleton<Ranks>();
builder.Services.AddHttpClient<SteamProfile>();
builder.Services.AddHttpClient<PanelStatus>();
builder.Services.AddSingleton<History>();
builder.Services.AddSingleton<Tickets>();
builder.Services.AddSingleton<PlayerNotes>();
builder.Services.AddSingleton<Offences>();   // Punishments given from the panel for a rule (RuleBook)
builder.Services.AddSingleton<Notices>();
builder.Services.AddSingleton<Backup>();
builder.Services.AddSingleton<ScheduledBackups>();
builder.Services.AddHostedService<BackupClock>();
builder.Services.AddSingleton<Jobs>();
builder.Services.AddSingleton<TaskRunner>();
builder.Services.AddSingleton<Seasons>();   // The hall of fame, on JobClock's tick
builder.Services.AddHostedService<JobClock>();
builder.Services.AddSingleton<DataCleanup>();
builder.Services.AddHostedService(services => services.GetRequiredService<DataCleanup>());
builder.Services.AddSingleton<PanelLists>();
builder.Services.AddSingleton<MapPictures>();
builder.Services.AddSingleton<RankPictures>();
builder.Services.AddSingleton<MissionIcons>();
builder.Services.AddSingleton<UserPrefs>();
builder.Services.AddSingleton<Sessions>();
builder.Services.AddSingleton<Loadouts>();
builder.Services.AddSingleton<SiteTheme>();
builder.Services.AddTransient<GmmPanel.Pages.LayoutModel>();   // The layout's: a new one for each page drawn
builder.Services.AddHttpClient("discord", client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton(services => new Discord(store, services.GetRequiredService<IHttpClientFactory>().CreateClient("discord"), services.GetRequiredService<ILogger<Discord>>(), services));
PanelPermissions.Store = store;

// cloudflared runs on this machine (or next to the panel in Docker); only it may say who the visitor is
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    foreach (string network in panel.GetSection("TrustedProxies").Get<string[]>() ?? Array.Empty<string>())
        options.KnownIPNetworks.Add(TrustedProxy.Parse(network));
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "gmmpanel";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.SlidingExpiration = true;
        options.LoginPath = "/signin";
        options.AccessDeniedPath = "/denied";
        // A background htmx poll after the session ended gets 401 (panel.js says so) rather than the sign-in page
        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Headers.ContainsKey("HX-Request"))
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else
                context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
        // Every sign-in (Steam or development) is listed in Sessions, its id in the cookie. A sign-in in a browser that was
        // already signed in replaces that one rather than listing the browser twice
        options.Events.OnSigningIn = async context =>
        {
            Sessions sessions = context.HttpContext.RequestServices.GetRequiredService<Sessions>();
            string? steamId = context.Principal?.FindFirst(PanelUser.SteamIdClaim)?.Value;
            if (steamId == null)
                return;
            AuthenticateResult before = await context.HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (before.Properties?.Items.TryGetValue(Sessions.Key, out string? old) == true && old != null)
                sessions.End(steamId, only: old);
            context.Properties.Items[Sessions.Key] = sessions.Start(steamId, context.HttpContext.Request.Headers.UserAgent);
        };
        // panel.json is the truth on every request: a removed panel admin is a player from the next click. A sign-in ended
        // on My profile (or one from before sign-ins were listed) is signed out
        options.Events.OnValidatePrincipal = async context =>
        {
            PanelUser? user = context.Principal == null ? null : PanelUser.From(context.Principal, store);
            if (user != null && !context.HttpContext.RequestServices.GetRequiredService<Sessions>()
                    .Touch(context.Properties.Items.TryGetValue(Sessions.Key, out string? sid) ? sid : null, user.SteamId))
                user = null;
            if (user == null)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }
            context.ReplacePrincipal(PanelUser.Principal(user, CookieAuthenticationDefaults.AuthenticationScheme));
        };
    })
    .AddSteam(options =>
    {
        // Anyone with a Steam account may sign in: panel admins get the panel, everyone else is a player whose rights on each
        // server come from that server's admin flags. While setup is open, only the person who typed the setup code may sign
        // in, and they become the first panel admin.
        options.Events.OnTicketReceived = async context =>
        {
            HttpContext http = context.HttpContext;
            AuditLog audit = http.RequestServices.GetRequiredService<AuditLog>();
            SetupState setup = http.RequestServices.GetRequiredService<SetupState>();
            string? claimed = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            string? steamId = PanelUser.SteamIdFromOpenId(claimed);
            string from = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            if (steamId == null)
            {
                context.Response.Redirect("/signin?failed=1");
                context.HandleResponse();
                return;
            }

            AdminEntry? entry = store.FindAdmin(steamId) ?? setup.Claim(http, steamId);
            if (entry == null && setup.Needed)
            {
                context.Response.Redirect("/setup");
                context.HandleResponse();
                return;
            }
            string name = entry?.Name is { Length: > 0 } known ? known : await http.RequestServices.GetRequiredService<SteamProfile>().NameAsync(steamId);
            if (entry != null)
                audit.Write($"{name} ({steamId})", "sign in", null, true, $"panel admin, from {from}");
            context.Principal = PanelUser.Principal(steamId, name, entry != null ? Roles.Admin : Roles.Player, CookieAuthenticationDefaults.AuthenticationScheme);
            StepUp.Stamp(context.Properties ??= new AuthenticationProperties());
            // A panel admin's sign-in while no server is added yet (the admin came from "admin add", so the setup code was
            // never asked for): the setup page, for the first server and its token
            if (entry != null && store.Current.Servers.Count == 0)
                context.ReturnUri = "/setup";
        };
        options.Events.OnRemoteFailure = context =>
        {
            context.Response.Redirect("/signin?failed=1");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization(options =>
{
    // Signed in by default; each server page then checks that person's flags on that server (Auth/Access.cs). The panel's own
    // pages (audit log, panel admins and servers) are for panel admins only.
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    options.AddPolicy("paneladmin", policy => policy.RequireAuthenticatedUser().RequireRole(Roles.Admin));
});

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "gmmpanel.af";
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.HeaderName = "RequestVerificationToken";
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("signin", context => PerAddress(context, 10));
    // A host's servers often share one address, and all connect at once when the panel comes back
    options.AddPolicy("agent", context => PerAddress(context, 60));
    // A home, a school or a phone network shares one address: what an open tab asks for by itself (the server list 6 times a
    // minute, who's on a server twice) is counted apart, so tabs left open don't use up what opening pages gets
    options.AddPolicy("public", context => context.Request.Path == "/" && context.Request.Query["handler"] == "List"
        || context.Request.Path.StartsWithSegments("/server") && context.Request.Query["handler"] == "Live" ? PerAddress(context, 600, "refresh ") : PerAddress(context, 90));
    // Pictures and videos: one page asks for many, and a video asks again as it plays
    options.AddPolicy("files", context => PerAddress(context, 600));
});

// Pages are UTF-8: let every script through as itself (Cyrillic, Chinese ...) instead of &#x...; codes. Still HTML-encoded.
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(options =>
    options.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));

builder.Services.AddRazorPages(options =>
{
    foreach (string page in new[] { "/SignIn", "/Denied", "/Error", "/Setup", "/Index", "/Bans", "/Stats", "/ServerInfo", "/Search", "/Privacy", "/Widget", "/Rules", "/Own", "/Modes", "/Vip", "/Missions", "/PublicProfile", "/PublicLoadout", "/Staff" })
        options.Conventions.AllowAnonymousToPage(page);
    options.Conventions.AuthorizeFolder("/Audit", "paneladmin");
    options.Conventions.AuthorizePage("/Site", "paneladmin");
    options.Conventions.AuthorizePage("/Tasks");
    options.Conventions.AuthorizePage("/Overview");
});

builder.Services.AddHsts(options => options.MaxAge = TimeSpan.FromDays(180));

// The panel's text files go out compressed (StaticAssets), also behind a proxy that doesn't compress (the docs' Caddy)
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = StaticAssets.Compressed;
    // The first of these a browser takes. At a level quick enough to do on each request, gzip makes these files a little
    // smaller than Brotli
    options.Providers.Add<GzipCompressionProvider>();
    options.Providers.Add<BrotliCompressionProvider>();
});
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);

var app = builder.Build();
store.Logger = app.Logger;
// Until the panel ends. The wait is for a command that's just finishing
IDisposable? running = null;
try
{
    running = store.Hold(TimeSpan.FromSeconds(2));
    if (running == null)
        app.Logger.LogWarning("Another panel is running on {Data}. Two at once overwrite each other's records: stop one", store.DataDirectory);
}
catch (UnauthorizedAccessException error)
{
    app.Logger.LogWarning("The panel can't use its own panel.lock: {Error}", error.Message);   // Made by a command run as someone else (sudo): no reason not to start
}
using IDisposable? held = running;

// A backup restore waiting from Site settings goes in now, before any store reads the data folder
new Backup(store).ApplyPending(app.Logger);

// Its settings next, before anything asks for one: without them the panel would open as a new one, with the setup page for
// everyone and old records cleaned up by the standard limits. Docker and systemd start it again, so it's up once they're readable
if (store.CantStart(TimeSpan.FromSeconds(10)) is string unreadable)
{
    app.Logger.LogCritical("The panel can't start. {Problem}", unreadable);
    await app.DisposeAsync();   // Writes the log's last lines
    return 1;
}

// Then every store sets up its tables in panel.db and moves in the old JSON file it finds (the first start after updating,
// or after an old backup was restored), so the old files are gone from the start rather than on each one's first use
foreach (Type type in new[] { typeof(Tickets), typeof(PlayerNotes), typeof(Offences), typeof(UserPrefs), typeof(Loadouts), typeof(Sessions), typeof(Jobs), typeof(AuditLog), typeof(Notices), typeof(History) })
    app.Services.GetRequiredService(type);

if (app.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(panel["DevSignInAs"]))
    app.Logger.LogWarning("Development sign-in is on for {SteamId} and the demo accounts. It only answers requests from this machine, addressed to localhost or 127.0.0.1, that didn't come through Cloudflare. Never run Development behind the tunnel.", panel["DevSignInAs"]);

// Steam sends people back to the address they came on, so only the panel's own names should be answered
// (names left empty in Docker's .env make it ";", which allows any too)
string[] allowedHosts = (builder.Configuration["AllowedHosts"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
if (!app.Environment.IsDevelopment() && (allowedHosts.Length == 0 || allowedHosts.Contains("*")))
    app.Logger.LogWarning("AllowedHosts isn't set: the panel answers to any host name. Set it to the panel's own (and the agents') host names, like panel.example.com;agent.example.com.");

app.UseForwardedHeaders();

// Outside Development the panel only answers https (as cloudflared reports it), so cookies are never sent in the clear,
// and browsers are told to use https only (HSTS) so they never try http first
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.Use((context, next) =>
    {
        if (context.Request.IsHttps || context.Request.Path == "/healthz")
            return next();
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return context.Response.WriteAsync("Open the panel through its https address. Behind a proxy, add it to Panel:TrustedProxies (see Installation, Other ways to host).");
    });
}

app.UseExceptionHandler("/Error");
app.UseStatusCodePagesWithReExecute("/Error", "?code={0}");
app.Use(GmmPanel.Data.SitePages.Route);
app.Use(SecurityHeaders.Add);
app.Use(PartDenied.Answer);

// The page files are inside the executable, so one file is the whole panel
// In Development, straight from the source folder when it's there (dotnet run / dotnet watch from the repo), uncached, so a
// CSS or JS edit shows on reload without a rebuild
string? sourceWwwroot = app.Environment.IsDevelopment()
    ? new[] { Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot")) }
        .FirstOrDefault(Directory.Exists)
    : null;
// Only a file's address (site.css, theme.css, status.json) is compressed, never a page
app.UseWhen(context => StaticAssets.IsFile(context.Request.Path), files => files.UseResponseCompression());
IFileProvider staticFiles = sourceWwwroot != null ? new PhysicalFileProvider(sourceWwwroot) : new ManifestEmbeddedFileProvider(Assembly.GetExecutingAssembly(), "wwwroot");
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = staticFiles,
    ContentTypeProvider = ContentTypes(),
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = StaticAssets.CacheControl(context.Context.Request.Path, context.Context.Request.Query["v"], sourceWwwroot != null)
});
if (sourceWwwroot != null)
    app.Logger.LogInformation("Development: static files from {Folder}", sourceWwwroot);

app.UseRouting();

// The request's address, for the limit on what one visitor may ask the game servers
app.Use((context, next) =>
{
    GmmPanel.Agents.Visitor.Address = LimitKey.Of(context.Connection.RemoteIpAddress);
    return next(context);
});

// The request's language, for T("...") in pages and Format (Lang.cs)
app.Use((context, next) =>
{
    GmmPanel.Data.Lang.Current = GmmPanel.Data.Lang.Pick(context.Request.Cookies[GmmPanel.Data.Lang.Cookie],
        context.RequestServices.GetRequiredService<PanelStore>().Current.Site.Language, context.Request.Headers.AcceptLanguage);
    return next(context);
});

// The footer's picker: remembers the language for a year, then back to the page
app.MapPost("/lang", (HttpContext context) =>
{
    if (!context.Request.HasFormContentType)
        return Results.BadRequest();
    string code = context.Request.Form["code"].ToString();
    if (GmmPanel.Data.Lang.Languages.Any(l => l.Code == code))
        context.Response.Cookies.Append(GmmPanel.Data.Lang.Cookie, code, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, MaxAge = TimeSpan.FromDays(365), IsEssential = true });
    string back = context.Request.Form["back"].ToString();
    return Results.LocalRedirect(GmmPanel.Data.Markdown.OwnPath(back) ? back : "/");
}).AllowAnonymous();

// Before there's a panel admin, every page is the setup wizard (static files, the Steam return, health and agents aside)
app.Use((context, next) =>
{
    string path = context.Request.Path.Value ?? "/";
    bool open = path.StartsWith("/setup", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/signin", StringComparison.OrdinalIgnoreCase)
        || path is "/healthz" or "/agent" or "/error" || Path.HasExtension(path);
    if (!open && context.RequestServices.GetRequiredService<SetupState>().Needed)
    {
        context.Response.Redirect("/setup");
        return Task.CompletedTask;
    }
    return next();
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// The address panel admins use is the panel's public one: Discord posts link to it (Discord.Learn skips local addresses)
app.Use((context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true && context.Request.Method == "GET" && !Path.HasExtension(context.Request.Path.Value)
        && PanelUser.From(context.User, store)?.IsPanelAdmin == true)
        context.RequestServices.GetRequiredService<Discord>().Learn(context.Request.Host.Value ?? "");
    return next();
});
app.Use(async (context, next) =>
{
    await next();
    StaffSignIn.Note(context, store);
});
app.UseWebSockets();

app.Map("/agent", (HttpContext context, AgentHub hub) => hub.HandleAsync(context))
    .AllowAnonymous()
    .RequireRateLimiting("agent");

// The old All servers page: now the main page. Its search and order still apply
app.MapGet("/servers", (HttpContext context) => Results.LocalRedirect("/" + context.Request.QueryString)).AllowAnonymous();

app.MapGet("/appearance", () => Results.LocalRedirect("/")).AllowAnonymous();   // Its theme and motion are in the account menu now

app.MapGet("/healthz", (Health health) => health.Answer()).AllowAnonymous();

// Every server's public status as JSON, for a Discord bot or a website: what the public dashboard shows, nothing more.
// Any site may read it (CORS *); rate limited like the public pages.
app.MapGet("/status.json", (PanelStore panelStore, GmmPanel.Agents.AgentRegistry registry, HttpContext context) =>
{
    // The status widget switched off (Site settings, Features): no JSON either
    if (!Features.On(panelStore.Current, "widget"))
        return Results.NotFound();
    context.Response.Headers.AccessControlAllowOrigin = "*";
    var servers = panelStore.Current.Servers.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s =>
    {
        var view = registry.Get(s.Name);
        var status = view.Status;
        return new
        {
            name = view.Name,
            online = view.Online,
            players = view.Online ? status?.Players ?? 0 : 0,
            maxPlayers = status?.MaxPlayers ?? 0,
            mode = status?.Mode.Label,
            map = status?.Map.Label,
            connect = view.Online ? view.ConnectAddress : null
        };
    });
    return Results.Json(new { servers }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
}).AllowAnonymous().RequireRateLimiting("public");

// The site look as a stylesheet, and its logo picture (Site settings), for everyone
app.MapGet("/theme.css", (SiteTheme theme, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    return Results.Text(theme.Css(), "text/css");
}).AllowAnonymous();
app.MapGet("/branding/{name}", (string name, SiteTheme theme, HttpContext context) =>
{
    if (!theme.Serves(name))
        return Results.NotFound();
    string path = Path.Combine(theme.Folder, name);
    if (!File.Exists(path))
        return Results.NotFound();
    context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    // An SVG opened on its own runs nothing, even though it's cleaned on upload
    if (name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
    return Results.File(path, SiteTheme.ContentType(name));
}).AllowAnonymous().RequireRateLimiting("files");
// The web app manifest, from the site's name, accent and icon (WebManifest): an hour, so a new look reaches home screens soon
app.MapGet("/manifest.webmanifest", (SiteTheme theme, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "public, max-age=3600";
    return Results.Text(WebManifest.Json(theme), "application/manifest+json");
}).AllowAnonymous().RequireRateLimiting("files");

// Connect from a link (Discord's Connect button can't open steam:// itself): straight to the game
app.MapGet("/connect/{name}", (string name, GmmPanel.Agents.AgentRegistry registry) =>
    registry.Find(name)?.ConnectAddress is { } address ? Results.Redirect($"steam://connect/{address}") : Results.Redirect($"/server/{Uri.EscapeDataString(name)}")).AllowAnonymous();

// Map pictures (data/maps), for everyone: Workshop previews, public anyway
app.MapGet("/maps/{name}", (string name, MapPictures maps, HttpContext context) =>
{
    var file = maps.Find(name);
    if (file == null)
        return Results.NotFound();
    // The address with the file's version (MapPictures.UrlFor) never shows another picture: kept a year, not even checked
    context.Response.Headers.CacheControl = context.Request.Query["v"] == MapPictures.Version(file.Value.Path) ? "public, max-age=31536000, immutable" : "public, max-age=86400";
    return Results.File(file.Value.Path, file.Value.Type);
}).AllowAnonymous().RequireRateLimiting("files");

app.MapGet("/ranks/{name}", (string name, RankPictures ranks, HttpContext context) => Art(ranks.Find(name), context)).AllowAnonymous().RequireRateLimiting("files");
app.MapGet("/icons/{name}", (string name, MissionIcons icons, HttpContext context) => Art(icons.Find(name), context)).AllowAnonymous().RequireRateLimiting("files");

static IResult Art((string Path, string Type)? file, HttpContext context)
{
    if (file == null)
        return Results.NotFound();
    context.Response.Headers.CacheControl = "public, max-age=86400";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";   // An SVG opened on its own runs nothing
    return Results.File(file.Value.Path, file.Value.Type);
}

app.MapGet("/media/{name}", (string name, Backgrounds backgrounds, HttpContext context) =>
{
    // The backgrounds (data/backgrounds) are public: everyone sees them, visitors too. Range requests let videos seek and loop
    var file = backgrounds.Find(name);
    if (file == null)
        return Results.NotFound();
    context.Response.Headers.CacheControl = "public, max-age=86400";
    return Results.File(file.Value.Path, file.Value.Type, enableRangeProcessing: true);
}).AllowAnonymous().RequireRateLimiting("files");

// Search engines (Site settings, Features, with the public address): robots.txt keeps crawlers away while it's off, and
// names the sitemap of the public pages while it's on (SearchEngines)
app.MapGet("/robots.txt", (PanelStore panelStore) => Results.Text(SearchEngines.Robots(panelStore.Current), "text/plain; charset=utf-8"))
    .AllowAnonymous().RequireRateLimiting("public");
app.MapGet("/sitemap.xml", (PanelStore panelStore, Ranks ranks) =>
    SearchEngines.Sitemap(panelStore.Current, (panelStore.Current.Servers.Count > 0 && Features.On(panelStore.Current, "playtime")) || ranks.Ready) is { } sitemap
        ? Results.Text(sitemap, "application/xml; charset=utf-8") : Results.NotFound())
    .AllowAnonymous().RequireRateLimiting("public");

// /.well-known/security.txt (RFC 9116): where to report a security problem, when the owner sets Panel:SecurityContact
// (a mailto: or https: address). Not set: the address isn't served
string? securityContact = panel["SecurityContact"]?.Trim();
if (securityContact is { Length: > 0 } && (securityContact.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || securityContact.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
    app.MapGet("/.well-known/security.txt", () => Results.Text(
        $"Contact: {securityContact}\nExpires: {DateTime.UtcNow.Date.AddYears(1):yyyy-MM-ddT00:00:00Z}\nPreferred-Languages: en\n", "text/plain; charset=utf-8"))
        .AllowAnonymous().RequireRateLimiting("public");

app.MapRazorPages();

// An address that's no page is a 404 for everyone, visitors too (the error page says so), not a sign-in: without this the
// signed-in-by-default policy sent visitors to /signin for any typo. A real page that needs a sign-in still asks for one
app.MapFallback("{*path}", () => Results.NotFound()).AllowAnonymous();

// Everything the panel answers is known now: no page of the owner's takes one of these addresses
GmmPanel.Data.SitePages.Reserve(((IEndpointRouteBuilder)app).DataSources, staticFiles,
    app.Services.GetRequiredService<IOptionsMonitor<SteamAuthenticationOptions>>().Get(SteamAuthenticationDefaults.AuthenticationScheme).CallbackPath);

app.Logger.LogInformation("GameModeManager panel {Version}, data in {Data}", typeof(Program).Assembly.GetName().Version, store.DataDirectory);
app.Services.GetRequiredService<SetupState>().LogCode();

app.Run();
return 0;

static RateLimitPartition<string> PerAddress(HttpContext context, int perMinute, string what = "") =>
    RateLimitPartition.GetFixedWindowLimiter(what + LimitKey.Of(context.Connection.RemoteIpAddress),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

// The web app manifest (installing the panel on a phone's home screen) isn't in ASP.NET's default list
static Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider ContentTypes()
{
    var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
    types.Mappings[".webmanifest"] = "application/manifest+json";
    return types;
}

public partial class Program;
