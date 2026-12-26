using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// gmmpanel player forget: nothing in panel.db says who they were afterwards, and what's someone else's too is still there
public sealed class PlayerForgetTests : IDisposable
{
    private const string Them = "76561197960265728", Other = "76561197960265729", Mod = "76561197960265730";
    private const string Name = "Quokka", Former = "Wombat x=1";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    public PlayerForgetTests() => Directory.CreateDirectory(Path.Combine(_dir, "history", "Surf", "chat"));

    public void Dispose() => TestFolder.Delete(_dir);

    private void Put(string file, object value) => File.WriteAllText(Path.Combine(_dir, file), JsonSerializer.Serialize(value, JsonSerializerOptions.Web));

    // A panel that has known them in every way it can: a player, someone who writes reports, someone reported, and staff
    private PanelStore Panel()
    {
        Put("panel.json", new { servers = new[] { new { name = "Surf" } } });
        Put("history/players.json", new[]
        {
            new History.PlayerRecord { SteamId = Them, Name = Name, Names = new() { Name, Former }, FirstSeen = _now.AddDays(-9), LastSeen = _now.AddDays(-1), Seconds = 7200, Country = "AU" },
            new History.PlayerRecord { SteamId = Other, Name = "Other", Names = new() { "Other" }, FirstSeen = _now.AddDays(-9), LastSeen = _now.AddDays(-1), Seconds = 60 }
        });
        File.WriteAllLines(Path.Combine(_dir, "history", "Surf", "chat", $"{_now:yyyy-MM-dd}.jsonl"), new[] { (Them, Name), (Other, "Other") }.Select(p =>
            JsonSerializer.Serialize(new History.ChatLine(_now, p.Item1, p.Item2, "CT", "hello", false), JsonSerializerOptions.Web)));
        Put("notices.json", new[] { Them, Other }.ToDictionary(id => id, _ => new Notices.Person { Checked = _now, Items = new() { new("n1", _now, "ban", "You were banned ({0}).", "1d", "", false) } }));

        var store = new PanelStore(_dir);
        Assert.Null(PlayerData.Problem(store, Them));   // Every store starts, and reads the files above
        using (var sessions = new Sessions(store, NullLogger<Sessions>.Instance))
        {
            sessions.Start(Them, "Chrome/");
            sessions.Start(Other, "Chrome/");
        }
        var prefs = new UserPrefs(store, NullLogger<UserPrefs>.Instance);
        prefs.SetDiscord(Them, "quokka.example");
        prefs.SetHidden(Other, true);
        new Loadouts(store, NullLogger<Loadouts>.Instance).Add(Them, "Mine", new());
        var notes = new PlayerNotes(store, NullLogger<PlayerNotes>.Instance);
        notes.Add(Them, Mod, "Mod", $"{Name} spams");
        notes.Add(Other, Them, Name, "Warned twice");
        var offences = new Offences(store);
        RuleBook.Rule rule = RuleBook.Read("No cheats | ban 1d")[0];
        offences.Add(Them, rule, "ban", 1440, Mod, "Mod", "Surf");
        offences.Add(Other, rule, "ban", 1440, Them, Name, "Surf");
        store.Db.Write((c, t) =>
        {
            foreach (string id in new[] { Them, Other })
            {
                PanelDb.Execute(c, t, "INSERT INTO history_days (steamid, day, server, seconds) VALUES (@id, 20261201, 'Surf', 60)", ("@id", id));
                PanelDb.Execute(c, t, "INSERT INTO history_player_maps (steamid, map, label, seconds, last) VALUES (@id, 'de_dust2', '', 60, 1)", ("@id", id));
                PanelDb.Execute(c, t, "INSERT INTO seasons_start (steamid, seconds) VALUES (@id, 60)", ("@id", id));
                PanelDb.Execute(c, t, "INSERT INTO seasons_winners (month, board, place, steamid, name, value, rank, rank_no) VALUES ('2026-11', 'played', 1, @id, @name, 60, '', '')", ("@id", id), ("@name", id == Them ? Name : "Other"));
            }
        });
        return store;
    }

    private static Tickets Tickets(PanelStore store) => new(store, NullLogger<Tickets>.Instance);

    // What of panel.db still has one of these words, as "table.column: value"
    private static List<string> Holding(PanelStore store, params string[] words) => store.Db.Read(c =>
    {
        var found = new List<string>();
        foreach (var (table, column) in List(c, "SELECT m.name, p.name FROM sqlite_master m, pragma_table_info(m.name) p WHERE m.type = 'table'"))
            foreach (var (value, _) in List(c, $"SELECT CAST({column} AS TEXT), '' FROM {table} WHERE {column} IS NOT NULL"))
                if (words.Any(w => value.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    found.Add($"{table}.{column}: {value}");
        return found;
    });

    private static List<(string, string)> List(SqliteConnection c, string sql)
    {
        using SqliteCommand command = PanelDb.Command(c, null, sql);
        using SqliteDataReader row = command.ExecuteReader();
        var rows = new List<(string, string)>();
        while (row.Read())
            rows.Add((row.GetString(0), row.GetString(1)));
        return rows;
    }

    [Fact]
    public void NothingSaysWhoTheyWere()
    {
        PanelStore store = Panel();
        Tickets tickets = Tickets(store);
        Assert.Null(tickets.Add(new() { Kind = "appeal", SteamId = Them, Name = Name, TargetSteamId = Them, TargetName = Name, Text = "Please lift it" }));
        Assert.Null(tickets.Add(new() { Kind = "report", Server = "Surf", SteamId = Them, Name = Name, TargetSteamId = Mod, TargetName = "Cheater", Text = "Aimbot", Evidence = "https://example.com/quokka" }));
        Assert.Null(tickets.Add(new() { Kind = "report", Server = "Surf", SteamId = Mod, Name = "Mod", TargetSteamId = Mod, TargetName = "Cheater", Text = "Aimbot too" }));
        Assert.Null(tickets.Add(new() { Kind = "report", Server = "Surf", SteamId = Other, Name = "Other", TargetSteamId = Them, TargetName = Name, Text = $"{Former} walls" }));
        string wrote = tickets.By(Them).Single(t => t.Kind == "report" && t.SteamId == Them).Id, about = tickets.By(Other).Single().Id;
        tickets.AddComment(wrote, new(Name, Them, _now, "More tomorrow", true));
        tickets.AddComment(about, new("Mod", Mod, _now, $"Watched {Name}, clean", false));
        Assert.True(tickets.SetStatus(wrote, "CLOSED", "Mod", Mod, "Ban", 60));
        Assert.Equal(1, tickets.CloseOthers(Mod, wrote, "Mod", Mod, $"Closed with the report from {Name} ({wrote}).", null));
        Assert.True(tickets.Claim(about, Name, Them, true));
        Assert.Null(tickets.Add(new() { Kind = "appeal", SteamId = Other, Name = "Other", TargetSteamId = Other, TargetName = "Other", Text = "Sorry about it" }));
        string answered = tickets.By(Other).Single(t => t.Kind == "appeal").Id;
        Assert.True(tickets.SetStatus(answered, "ACCEPTED", Name, Them));

        var audit = new AuditLog(store, NullLogger<AuditLog>.Instance);
        audit.Write($"{Name} ({Them})", "sign in", null, true, "panel admin, from 192.0.2.1");
        audit.Write($"Mod ({Mod})", $"moderate source=simpleadmin list=bans action=ban name={Name} the 2nd steamid={Them} minutes=60 reason=Cheating", "Surf", true, $"Banned {Name}: sent to CS2-SimpleAdmin.");
        audit.Write($"Mod ({Mod})", $"moderate source=simpleadmin list=mutes action=gag steamid={Them} name={Former} minutes=60", "Surf", true, "");
        audit.Write($"Mod ({Mod})", $"report {about} closed ({Name} {Them})", "Surf", true, "");
        audit.Write($"Other ({Other})", $"report sent about {Name} ({Them})", "Surf", true, "");
        audit.Write($"Mod ({Mod})", $"note added on {Them}", null, true, "");
        audit.Write($"Mod ({Mod})", $"panel admin remove {Name} ({Them})", null, true, "");
        audit.Write($"Mod ({Mod})", "rules", null, true, "");

        string[] words = { Them, Name, Former };
        Assert.True(Holding(store, words).Count > 30);
        var seen = PlayerData.Forget(store, Them, delete: false);
        Assert.True(Holding(store, words).Count > 30);   // Counting them changes nothing
        Assert.Equal(seen, PlayerData.Forget(store, Them, delete: true));
        Assert.Empty(Holding(store, words));
        Assert.Empty(PlayerData.Forget(store, Them, delete: true));   // Again: nothing left
        // Nor in the file's free pages, or its -wal
        PanelDb.Release(_dir);
        foreach (string file in Directory.GetFiles(_dir, "panel.db*"))
            Assert.DoesNotContain(Name, File.ReadAllText(file, System.Text.Encoding.Latin1));

        // What's others' too is still there, without them
        tickets = Tickets(store);
        Tickets.Ticket report = tickets.Find(about)!;
        Assert.Equal(("CLOSED", "close", "GmmPanel", "Deleted player", "Removed"), (report.Status, report.Outcome, report.HandledBy, report.TargetName, report.Text));
        Assert.Equal(("Aimbot", "Deleted player", "Ban", "Cheater"), (tickets.Find(wrote)!.Text, tickets.Find(wrote)!.Name, tickets.Find(wrote)!.Outcome, tickets.Find(wrote)!.TargetName));
        Assert.Equal("More tomorrow", Assert.Single(tickets.Find(wrote)!.Comments).Text);
        Assert.Equal(("ACCEPTED", "Deleted player"), (tickets.Find(answered)!.Status, tickets.Find(answered)!.HandledBy));
        Assert.Empty(tickets.By(Them));
        Assert.Empty(tickets.ReportsAbout("", wrote, null));   // Players without their data aren't all the same one
        Assert.Equal("Warned twice", Assert.Single(new PlayerNotes(store, NullLogger<PlayerNotes>.Instance).For(Other)).Text);
        Assert.Single(new Offences(store).For(Other));
        using var history = new History(store, NullLogger<History>.Instance);
        Assert.Equal(Other, Assert.Single(history.All()).SteamId);
        Assert.Equal(Other, Assert.Single(history.Chat(null, null, "", 1, 25).Rows).SteamId);
        Assert.True(new UserPrefs(store, NullLogger<UserPrefs>.Instance).IsHidden(Other));
        foreach (string table in new[] { "history_days", "history_player_maps", "seasons_start", "seasons_winners", "sessions", "notices", "notices_items" })
            Assert.Equal((table, 1L), (table, store.Db.Read(c => PanelDb.Scalar<long>(c, null, $"SELECT COUNT(*) FROM {table}"))));

        // The audit log says what was done, and still words it and finds it
        audit = new AuditLog(store, NullLogger<AuditLog>.Instance);
        List<AuditEntry> entries = audit.Find(new AuditSearch(_now.AddDays(-1)));
        Assert.Equal(new[] { "Signed in", "Banned deleted player", "Gagged deleted player", $"Report {about} closed (deleted player)", "Reported deleted player", "Note added on deleted player", "Panel admin remove deleted player", "Updated the rules" },
            entries.Select(e => AuditText.Describe(e.What).Title));
        Assert.Equal(("Deleted player", "panel admin"), (entries[0].Who, entries[0].Detail));   // Not the address they signed in from
        Assert.Equal("", entries[1].Detail);
        Assert.Equal("moderate source=simpleadmin list=mutes action=gag steamid=deleted player minutes=60", entries[2].What);
        Assert.Equal(1, audit.Count(new AuditSearch(_now.AddDays(-1), "banned deleted")));
    }

    // Every table is either one PlayerData takes them out of, or says nothing about people: a new one is added to one or the other
    [Fact]
    public void EveryTableIsAccountedFor()
    {
        string[] theirs = { "audit", "history_chat", "history_days", "history_player_maps", "history_players", "loadouts", "notes", "notices", "notices_items", "offences", "seasons_start", "seasons_winners",
            "sessions", "tickets", "tickets_comments", "users" };
        string[] nobodys = { "backups", "backups_next", "history_counts", "history_maps", "schema", "seasons_now", "jobs" };   // jobs: PlayerData.Problem has theirs deleted first
        PanelStore store = Panel();
        _ = new ScheduledBackups(store, new Backup(store), NullLogger<ScheduledBackups>.Instance);
        Assert.Equal(theirs.Concat(nobodys).Order(StringComparer.Ordinal), store.Db.Read(c => List(c, "SELECT name, '' FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'"))
            .Select(t => t.Item1).Order(StringComparer.Ordinal));
    }

    private static int Run(PanelStore store, string steamId, bool yes = false, string typed = "") => Cli.ForgetPlayer(store, steamId, yes, new StringReader(typed));

    // It asks first, and only "yes" deletes; --yes doesn't ask. The log says it happened, not to whom
    [Fact]
    public void TheCommandAsksAndLeavesALine()
    {
        PanelStore store = Panel();
        Assert.Equal(1, Run(store, "Quokka"));
        Assert.Equal(1, Run(store, Them, typed: ""));   // Nobody there to answer
        Assert.Equal(1, Run(store, Them, typed: "y\n"));
        Assert.NotEmpty(Holding(store, Them));
        Assert.Equal(0, Run(store, Them, typed: "yes\n"));
        Assert.Empty(Holding(store, Them, Name));
        AuditEntry line = Assert.Single(new AuditLog(store, NullLogger<AuditLog>.Instance).Latest(10));
        Assert.Equal(("command line", "Deleted a player's data", true), (line.Who, AuditText.Describe(line.What).Title, line.Ok));

        Assert.Equal(0, Run(store, Them, yes: true));   // Nothing about them: nothing to do
        Assert.Single(new AuditLog(store, NullLogger<AuditLog>.Instance).Latest(10));
        Assert.Equal(0, Run(store, Other, yes: true));
        Assert.Empty(Holding(store, Other));
    }

    // A running panel has them in memory and would write them back, so it's refused while one holds the folder
    [Fact]
    public void ARunningPanelIsStoppedFirst()
    {
        PanelStore store = Panel();
        using (store.Hold())
        {
            Assert.Null(new PanelStore(_dir).Hold());
            Assert.Equal(1, Run(store, Them, yes: true));
            Assert.NotEmpty(Holding(store, Them));
        }
        Assert.Equal(0, Run(store, Them, yes: true));
    }

    // Panel admins, and people whose scheduled tasks would run without their rights, are taken off those first
    [Fact]
    public void AdminsAndTaskMakersAreRefused()
    {
        PanelStore store = Panel();
        store.Change(data => data.Admins.Add(new AdminEntry { SteamId = Them, Name = Name }));
        Assert.Contains("admin remove", PlayerData.Problem(store, Them));
        Assert.Equal(1, Run(store, Them, yes: true));
        new Jobs(store, NullLogger<Jobs>.Instance).Add(new Jobs.Job { Kind = "restart", When = "every", Every = 60, BySteamId = Other });
        Assert.Contains("Tasks page", PlayerData.Problem(store, Other));
        Assert.NotEmpty(Holding(store, Them));
    }
}
