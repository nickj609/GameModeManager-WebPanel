using GmmPanel.Data;

namespace GmmPanel;

// Changing panel.json from the command line, so tokens are made safely and never typed into a file by hand, and deleting what's
// kept about one player:
//   gmmpanel admin add <SteamID64> admin [name] [--servers A,B]   (a panel admin; "owner" still works)
//   gmmpanel admin remove <SteamID64>
//   gmmpanel admin list
//   gmmpanel token new <server>       (adds the server, or replaces its token; the old one stops working)
//   gmmpanel server remove <server>
//   gmmpanel server list
//   gmmpanel player forget <SteamID64> [--yes]   (while the panel is stopped; --yes: without asking)
//   gmmpanel health                   (asks the running panel's /healthz: Docker's health check, as the image has no curl)
public static class Cli
{
    public static bool Handles(string command) => command is "admin" or "token" or "server" or "player" or "health" or "help" or "--help";

    public static string DataDirectory(IConfiguration configuration)
    {
        string directory = configuration["Panel:DataDirectory"] ?? "data";
        return Path.IsPathRooted(directory) ? directory : Path.Combine(AppContext.BaseDirectory, directory);
    }

    public static int Run(string[] args)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .Build();
        // Before the data folder is opened: Docker runs this every minute beside the panel itself
        if (args[0] == "health")
            return Health(configuration);
        var store = new PanelStore(DataDirectory(configuration));

        try
        {
            return (args[0], args.ElementAtOrDefault(1)) switch
            {
                ("admin", "add") when args.Length >= 4 => AddAdmin(store, args),
                ("admin", "remove") when args.Length == 3 => RemoveAdmin(store, args[2]),
                ("admin", "list") => ListAdmins(store),
                ("token", "new") when args.Length == 3 => NewToken(store, args[2]),
                ("server", "remove") when args.Length == 3 => RemoveServer(store, args[2]),
                ("server", "list") => ListServers(store),
                ("player", "forget") when args.Length == 3 || (args.Length == 4 && args[3] == "--yes") => ForgetPlayer(store, args[2], args.Length == 4, Console.In),
                _ => Help()
            };
        }
        catch (InvalidDataException exception)
        {
            return Fail(exception.Message);   // panel.json can't be read: which line, and what to do
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Fail($"Couldn't read or write in {store.DataDirectory}: {exception.Message}");
        }
        catch (Microsoft.Data.Sqlite.SqliteException exception)
        {
            return Fail($"Nothing was changed. {store.Db.Path} couldn't be used: {exception.Message}");
        }
    }

    private static int AddAdmin(PanelStore store, string[] args)
    {
        string steamId = args[2];
        string role = args[3].ToLowerInvariant();
        if (steamId.Length != 17 || !steamId.All(char.IsAsciiDigit))
            return Fail("The SteamID must be a SteamID64, 17 digits like 76561198000000000.");
        if (!Roles.IsValid(role))
            return Fail("The role must be admin, for a panel admin. Everyone else's rights come from the servers' own admin flags.");

        var servers = new List<string>();
        var nameParts = new List<string>();
        for (int i = 4; i < args.Length; i++)
        {
            if (args[i] == "--servers" && i + 1 < args.Length)
                servers.AddRange(args[++i].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            else
                nameParts.Add(args[i]);
        }

        store.Change(data =>
        {
            data.Admins.RemoveAll(admin => admin.SteamId == steamId);
            data.Admins.Add(new AdminEntry { SteamId = steamId, Role = role, Name = string.Join(" ", nameParts), Servers = servers });
        });
        Console.WriteLine($"{steamId} is now {role}{(servers.Count > 0 ? $" for {string.Join(", ", servers)}" : " for every server")}.");
        return 0;
    }

    private static int RemoveAdmin(PanelStore store, string steamId)
    {
        if (store.TryChange(data => data.Admins.RemoveAll(admin => admin.SteamId == steamId) == 0 ? $"{steamId} isn't in the admin list." : null) is string missing)
            return Fail(missing);
        Console.WriteLine($"Removed {steamId}. They're signed out on their next click.");
        return 0;
    }

    private static int ListAdmins(PanelStore store)
    {
        foreach (AdminEntry admin in store.Current.Admins)
            Console.WriteLine($"{admin.SteamId}  {admin.Role,-6}  {admin.Name}  {(admin.Servers.Count > 0 ? string.Join(", ", admin.Servers) : "every server")}");
        return 0;
    }

    private static int NewToken(PanelStore store, string server)
    {
        if (!PanelStore.IsServerName(server))
            return Fail("Server names use letters, digits, - and _ (up to 40), like Production or Test.");

        string token = store.NewServerToken(server);

        Console.WriteLine($"Token for {server} (shown once, the panel keeps only its hash):");
        Console.WriteLine();
        Console.WriteLine(token);
        Console.WriteLine();
        Console.WriteLine("Put it in GameModeManager's panel-secrets.json on that server as \"Token\". A server connected with the old token is cut off within a minute.");
        return 0;
    }

    private static int RemoveServer(PanelStore store, string server)
    {
        if (store.TryChange(data => data.Servers.RemoveAll(entry => entry.Name.Equals(server, StringComparison.OrdinalIgnoreCase)) == 0 ? $"There's no server called {server}." : null) is string missing)
            return Fail(missing);
        Console.WriteLine($"Removed {server}. Its token no longer works.");
        return 0;
    }

    private static int ListServers(PanelStore store)
    {
        foreach (ServerEntry server in store.Current.Servers)
            Console.WriteLine(server.Name);
        return 0;
    }

    // What the panel keeps about one player goes (PlayerData), once whoever runs it has seen what that is and said yes
    internal static int ForgetPlayer(PanelStore store, string steamId, bool yes, TextReader input)
    {
        if (!History.IsSteamId(steamId))
            return Fail("The SteamID must be a SteamID64, 17 digits like 76561198000000000.");
        if (!File.Exists(store.Db.Path))
            return Fail($"There's no panel.db in {store.DataDirectory}. Set Panel__DataDirectory to the panel's data folder.");
        using (IDisposable? alone = store.Hold())
        {
            if (alone == null)
                return Fail(StopFirst);
            if (PlayerData.Problem(store, steamId) is string problem)
                return Fail(problem);
        }
        List<PlayerData.Found> found = PlayerData.Forget(store, steamId, delete: false);
        if (found.Count == 0)
        {
            Console.WriteLine($"The panel keeps nothing about {steamId}.");
            return 0;
        }
        if (!yes)
        {
            Console.WriteLine($"What the panel keeps about {steamId}:");
            Print(found);
            Console.Write("Delete it? This can't be undone. Type yes: ");
            if (input.ReadLine()?.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) != true)
                return Fail("Nothing was deleted.");
        }
        // Held again, and not while it asked: a panel started meanwhile has the player in memory
        using IDisposable? held = store.Hold();
        if (held == null)
            return Fail(StopFirst);
        found = PlayerData.Forget(store, steamId, delete: true);
        new AuditLog(store, Microsoft.Extensions.Logging.Abstractions.NullLogger<AuditLog>.Instance).Write("command line", "player forgotten", null, true, $"{found.Sum(f => f.Count)} records");
        Console.WriteLine("Done:");
        Print(found);
        int logs = store.Current.Retention.LogDays;
        Console.WriteLine($"""

            Not changed, as they're copies and files of their own:
              backups, and the before-, restore-failed-, not-imported- and .corrupt- copies in {store.DataDirectory}
              the panel's log files, {(logs > 0 ? $"which go after {logs} days" : "which are kept for good")}
              bans, ranks and skins, which belong to the servers' plugins
            If they play again, the panel starts a new record of them.
            """);
        return 0;

        static void Print(List<PlayerData.Found> found)
        {
            foreach (PlayerData.Found f in found)
                Console.WriteLine($"  {f.Count,7:N0}  {f.What}{(f.Kept ? " (kept, without them)" : "")}");
        }
    }

    private const string StopFirst = "The panel is running, and would write the player back. Stop it first (docker compose stop panel), run this again, then start it.";

    // 0 when the panel answers on /healthz, 1 when it doesn't (Docker then shows it as unhealthy)
    internal static int Health(IConfiguration configuration)
    {
        try
        {
            (Uri address, string? host) = HealthAddress(configuration);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (host != null)
                request.Headers.Host = host;
            using HttpResponseMessage response = http.Send(request);
            if (response.IsSuccessStatusCode)
            {
                Console.WriteLine("ok");
                return 0;
            }
            return Fail($"{address} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
        catch (Exception error)
        {
            return Fail($"The panel didn't answer: {error.Message}");
        }
    }

    // The panel's first http address in Urls, as this machine reaches it, and the host name to send: with AllowedHosts set,
    // the panel turns away any other (requests through the tunnel carry its own name)
    internal static (Uri Address, string? Host) HealthAddress(IConfiguration configuration)
    {
        string[] urls = Split(configuration["Urls"]);
        BindingAddress bound = BindingAddress.Parse(urls.FirstOrDefault(u => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ?? urls.FirstOrDefault() ?? "http://127.0.0.1:5080");
        string ip = bound.Host is "*" or "+" or "0.0.0.0" ? "127.0.0.1" : bound.Host == "[::]" ? "[::1]" : bound.Host;
        string[] allowed = Split(configuration["AllowedHosts"]);
        string? host = allowed.Length == 0 || allowed.Contains("*") ? null
            : allowed[0].StartsWith("*.", StringComparison.Ordinal) ? "health" + allowed[0][1..] : allowed[0];
        return (new Uri($"{bound.Scheme}://{ip}:{bound.Port}/healthz"), host);

        static string[] Split(string? list) => (list ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    private static int Help()
    {
        Console.WriteLine("""
            gmmpanel                         start the panel
            gmmpanel admin add <SteamID64> admin [name] [--servers A,B]   (a panel admin; "owner" still works)
            gmmpanel admin remove <SteamID64>
            gmmpanel admin list
            gmmpanel token new <server>      make a server's token (shown once)
            gmmpanel server remove <server>
            gmmpanel server list
            gmmpanel player forget <SteamID64> [--yes]   delete what's kept about a player, while the panel is stopped
            gmmpanel health                  ask the running panel whether it's up (Docker's health check)
            """);
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
