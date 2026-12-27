using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

[CollectionDefinition(Name)]
public sealed class PanelCollection : ICollectionFixture<PanelHost>
{
    public const string Name = "Panel";
}

// One panel for all browser tests: the build next to these tests, in Development on a free local port with its own empty
// data folder, the owner added with "gmmpanel admin add", two FakeAgents connected as servers, and one headless Chromium.
//
// Sign-in is the panel's Development sign-in (Auth/DevSignIn.cs), which is only there when all three hold: the environment
// is Development, Panel:DevSignInAs is set, and the request comes from this machine with no proxy headers. Production has
// none of it: no test-only code was added to the panel for these tests.
public sealed partial class PanelHost : IAsyncLifetime
{
    public const string Owner = "76561198000000000";
    public const string Player = "76561198000000003";   // FakeAgent's sample player: ranks, missions and a ban

    // As in tools/demo.sh: name, mode, map, hostname, max players
    public static readonly (string Name, string Mode, string Map, string Host, int Max)[] Servers =
    [
        ("Production", "Casual", "de_dust2", "Example | Casual", 32),
        ("Test", "Competitive", "de_golden", "Example | Test", 10)
    ];

    private readonly List<Process> _processes = new();
    private readonly StringBuilder _log = new();
    private readonly Dictionary<string, string> _signedIn = new();
    private readonly SemaphoreSlim _signInLock = new(1, 1);
    private Dictionary<string, string> _environment = new();
    private string _data = "";
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public string BaseUrl { get; private set; } = "";
    public string DataDirectory => _data;   // Map pictures and the like, put there as the owner would

    // Screenshots of failed checks and the panel's own output, for CI to keep
    public static string Results { get; } = Path.Combine(AppContext.BaseDirectory, "browser-results");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Results);
        _data = Directory.CreateTempSubdirectory("gmmpanel-browser-").FullName;
        BaseUrl = $"http://127.0.0.1:{FreePort()}";
        _environment = new()
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["DOTNET_ENVIRONMENT"] = "Development",
            ["Panel__DataDirectory"] = _data,
            ["Panel__DevSignInAs"] = Owner,
            ["Urls"] = BaseUrl
        };

        await RunAsync(PanelDll, _environment, "admin", "add", Owner, "admin", "Dev Owner");
        var tokens = new Dictionary<string, string>();
        foreach (var server in Servers)
            tokens[server.Name] = await AddServerAsync(server.Name);

        // Ranks & missions, Store and VIP are off until the owner turns them on (Site settings, Features), and VIP needs its
        // perks written: the Missions, Store and VIP pages need them, and the header has all its links. Rules too, or /rules
        // is a 404
        string settings = Path.Combine(_data, "panel.json");
        JsonNode stored = JsonNode.Parse(File.ReadAllText(settings))!;
        JsonNode features = stored["integrations"] ??= new JsonObject();
        foreach (string feature in new[] { "ranks", "store", "vip" })
            features["feature:" + feature] = true;
        stored["vipPerks"] = "## Gold | $5 a month | For regulars\nReserved slot | Join when it's full\n[chat] Chat tag | Gold before your name";
        stored["vipLink"] = "https://example.gg/vip";
        stored["rules"] = "## General\nNo cheating, scripts or macros | ban 1w, permanent\nRespect other players\n## Voice\nNo mic spam";
        // The Servers page with everything that's off as the panel comes: the banner, the carousel's three slides, the game
        // modes, the chat commands and Explore
        JsonNode look = stored["site"] ??= new JsonObject();
        foreach (string part in new[] { "homeBanner", "homePlayer", "homeBoard", "homeMissions", "homeModes", "homeCommands", "homeOffers" })
            look[part] = true;
        look["homeCommandsText"] = "## Every mode\n!game Menu\n!rtv New map\n## Surf, Retakes | Two kinds\n!r Back to the start";
        // A page of the owner's own, linked nowhere: the header keeps the panel's links alone
        stored["ownPages"] = new JsonArray(new JsonObject { ["id"] = "own-guide", ["text"] = "New here? Start with this.\n## [star] Join | From the game\nOpen the **console** and connect.\n- Pick a server\n- Copy its address\n[Rules](/rules) [Discord](https://discord.gg/example)\n## Settings\nAny will do." });
        stored["pages"] = new JsonObject { ["own-guide"] = new JsonObject { ["label"] = "How to join", ["about"] = "In a minute", ["header"] = false, ["footer"] = false } };
        stored["links"] = new JsonArray(new JsonObject { ["label"] = "Discord", ["url"] = "https://discord.gg/example", ["icon"] = "discord" });
        File.WriteAllText(settings, stored.ToJsonString());

        Start("panel", PanelDll, _environment);
        using var http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(5) };
        await WaitForAsync("the panel to answer /healthz", async () => (await http.GetAsync("/healthz")).IsSuccessStatusCode);

        foreach (var server in Servers)
            Connect(server.Name, tokens[server.Name], server.Mode, server.Map, server.Host, server.Max);
        await WaitForAsync("every FakeAgent to connect", async () =>
        {
            using JsonDocument status = JsonDocument.Parse(await http.GetStringAsync("/status.json"));
            var online = status.RootElement.GetProperty("servers").EnumerateArray()
                .Where(s => s.GetProperty("online").GetBoolean()).Select(s => s.GetProperty("name").GetString()).ToHashSet();
            return Servers.All(s => online.Contains(s.Name));
        });

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new() { Headless = true });
    }

    public async Task DisposeAsync()
    {
        if (_browser != null)
            await _browser.DisposeAsync();
        _playwright?.Dispose();
        foreach (Process process in _processes)
        {
            try { process.Kill(entireProcessTree: true); process.WaitForExit(5000); }
            catch (InvalidOperationException) { }   // Already gone
            process.Dispose();
        }
        lock (_log)
            File.WriteAllText(Path.Combine(Results, "panel.log"), _log.ToString());
        try { Directory.Delete(_data, recursive: true); }
        catch (IOException) { }   // A file still held on Windows: it's in the temp folder
    }

    // A server on the panel's list, with its token for Connect. As "gmmpanel token new" adds one, which a running panel picks up
    public async Task<string> AddServerAsync(string name)
    {
        string output = await RunAsync(PanelDll, _environment, "token", "new", name);
        return TokenLine().Matches(output).Select(m => m.Value.Trim()).LastOrDefault()
            ?? throw new InvalidOperationException($"No token in the output of \"token new {name}\":\n{output}");
    }

    // Off the list again, so the other tests find the two servers they know. Its FakeAgent, if it got one, is stopped
    public async Task RemoveServerAsync(string name, Process? agent = null)
    {
        if (agent != null)
        {
            _processes.Remove(agent);
            agent.Kill(entireProcessTree: true);
            agent.Dispose();
        }
        await RunAsync(PanelDll, _environment, "server", "remove", name);
    }

    // A FakeAgent as one of the panel's servers
    public Process Connect(string name, string token, string mode, string map, string host, int max) =>
        Start(name, Path.Combine(Build("tools", "FakeAgent"), "FakeAgent.dll"), new(), BaseUrl.Replace("http://", "ws://") + "/agent", token, name, mode, map, host, max.ToString());

    // A browser tab signed in as steamId (null: signed out), in a language when one is given, at a size when one is given
    public async Task<IPage> OpenAsync(string? steamId = Owner, string? language = null, ViewportSize? size = null)
    {
        string? state = steamId == null ? null : await SignInAsync(steamId);
        IBrowserContext context = await _browser!.NewContextAsync(new()
        {
            BaseURL = BaseUrl,
            StorageState = state,
            ViewportSize = size ?? new ViewportSize { Width = 1280, Height = 800 },
            ColorScheme = ColorScheme.Dark
        });
        context.SetDefaultTimeout(15_000);
        if (language != null)
            await context.AddCookiesAsync([new Microsoft.Playwright.Cookie { Name = "gmm.lang", Value = language, Url = BaseUrl }]);
        return await context.NewPageAsync();
    }

    // The sign-in page's Development button, once per SteamID; later tabs reuse its cookies
    private async Task<string> SignInAsync(string steamId)
    {
        await _signInLock.WaitAsync();
        try
        {
            if (_signedIn.TryGetValue(steamId, out string? known))
                return known;
            await using IBrowserContext context = await _browser!.NewContextAsync(new() { BaseURL = BaseUrl });
            IPage page = await context.NewPageAsync();
            await page.GotoAsync("/signin");
            await page.Locator("input[name=steamId]").FillAsync(steamId);
            await page.GetByRole(AriaRole.Button, new() { Name = "Development sign-in" }).ClickAsync();
            await page.WaitForURLAsync(BaseUrl + "/");
            return _signedIn[steamId] = await context.StorageStateAsync();
        }
        finally
        {
            _signInLock.Release();
        }
    }

    public string PanelLog()
    {
        lock (_log)
            return _log.ToString();
    }

    private Process Start(string name, string dll, Dictionary<string, string> environment, params string[] args)
    {
        Process process = new() { StartInfo = Info(dll, environment, args) };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (_log) _log.Append('[').Append(name).Append("] ").AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (_log) _log.Append('[').Append(name).Append("] ").AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _processes.Add(process);
        return process;
    }

    private static async Task<string> RunAsync(string dll, Dictionary<string, string> environment, params string[] args)
    {
        using Process process = Process.Start(Info(dll, environment, args))!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"gmmpanel {string.Join(' ', args)} failed ({process.ExitCode}):\n{await output}\n{await errors}");
        return await output;
    }

    private static ProcessStartInfo Info(string dll, Dictionary<string, string> environment, string[] args)
    {
        // The dotnet that runs these tests, so the panel runs on the same SDK's runtime
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        info.ArgumentList.Add(dll);
        foreach (string arg in args)
            info.ArgumentList.Add(arg);
        foreach (var (key, value) in environment)
            info.Environment[key] = value;
        return info;
    }

    private async Task WaitForAsync(string what, Func<Task<bool>> ready)
    {
        var clock = Stopwatch.StartNew();
        Exception? last = null;
        while (clock.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (_processes.Any(p => p.HasExited))
            {
                last = new InvalidOperationException("The panel or a FakeAgent stopped.");
                break;
            }
            try
            {
                if (await ready())
                    return;
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
            {
                last = error;
            }
            await Task.Delay(500);
        }
        throw new TimeoutException($"Gave up waiting for {what}. {last?.Message}\n{PanelLog()}");
    }

    private static string PanelDll => Path.Combine(Build("src", "GmmPanel"), "gmmpanel.dll");

    // The output folder of a project beside these tests, in this build's configuration
    private static string Build(params string[] project)
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "GmmPanel.slnx")))
            folder = folder.Parent;
        if (folder == null)
            throw new DirectoryNotFoundException("GmmPanel.slnx isn't above " + AppContext.BaseDirectory);
        // bin/<Configuration>/<framework>/ here, and the same in the other project
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string path = Path.Combine([folder.FullName, .. project, "bin", output.Parent!.Name, output.Name]);
        return Directory.Exists(path) ? path : throw new DirectoryNotFoundException($"No build in {path}: build GmmPanel.slnx first.");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{40,}\r?$", RegexOptions.Multiline)]
    private static partial Regex TokenLine();
}
