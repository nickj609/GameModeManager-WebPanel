using System.Text;
using System.Text.Json;
using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The stores' old JSON files (JsonFile): saved whole, and one that can't be read set aside, never saved over. And the stores
// that moved into panel.db: each old file imported once (then deleted), each change written, and everything
// read back after a restart (a new instance on the same folder)
public sealed class StorageTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public StorageTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TestFolder.Delete(_dir);

    [Fact]
    public void MissingFileStartsEmpty()
    {
        Assert.Empty(JsonFile.Load<List<string>>(Path.Combine(_dir, "notes.json"), Json, NullLogger.Instance));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void SaveWritesWhatItUsedToAndNoTemp()
    {
        string path = Path.Combine(_dir, "jobs.json");
        var value = new List<string> { "a", "ü" };
        JsonFile.Save(path, value, Json);
        // UTF-8 without a BOM, as File.WriteAllText wrote it before
        Assert.Equal(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Json)), File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal(value, JsonFile.Load<List<string>>(path, Json, NullLogger.Instance));
    }

    [Fact]
    public void UnreadableFileIsSetAside()
    {
        string path = Path.Combine(_dir, "tickets.json");
        File.WriteAllText(path, "[{\"id\": 1,");
        Assert.Empty(JsonFile.Load<List<JsonElement>>(path, Json, NullLogger.Instance));
        Assert.False(File.Exists(path));
        var (file, kept) = Assert.Single(JsonFile.Unreadable(_dir));
        Assert.Equal("tickets.json", file);
        Assert.Matches(@"^tickets\.corrupt-\d{8}-\d{6}\.json$", kept);
        Assert.Equal("[{\"id\": 1,", File.ReadAllText(Path.Combine(_dir, kept)));
    }

    [Fact]
    public void EachUnreadableFileKeepsItsOwnCopy()
    {
        string path = Path.Combine(_dir, "notes.json");
        File.WriteAllText(path, "{");
        JsonFile.Load<Dictionary<string, string>>(path, Json, NullLogger.Instance);
        File.WriteAllText(path, "{{");
        JsonFile.Load<Dictionary<string, string>>(path, Json, NullLogger.Instance);
        var kept = JsonFile.Unreadable(_dir);
        Assert.Equal(2, kept.Count);
        Assert.All(kept, k => Assert.Equal("notes.json", k.File));
        Assert.Equal("{{", File.ReadAllText(Path.Combine(_dir, kept[0].Kept)));   // Newest first, in the same second too
    }

    // Every store whose old file goes into panel.db: one that can't be read is set aside as before, the store starts empty,
    // and its next write lands in panel.db, not in a new file. Another unreadable file later (an old backup restored) is set
    // aside too, and the store keeps the rows it had
    [Theory]
    [InlineData("tickets.json")]
    [InlineData("notes.json")]
    [InlineData("users.json")]
    [InlineData("loadouts.json")]
    [InlineData("sessions.json")]
    [InlineData("jobs.json")]
    public void StoreStartsEmptyBesideAnUnreadableFile(string name)
    {
        File.WriteAllText(Path.Combine(_dir, name), "{ not json");
        string table = Path.GetFileNameWithoutExtension(name);
        object Start() => name switch
        {
            "tickets.json" => NewTickets(),
            "notes.json" => NewNotes(),
            "users.json" => NewPrefs(),
            "loadouts.json" => NewLoadouts(),
            "sessions.json" => NewSessions(),
            _ => NewJobs()
        };
        object started = Start();
        Assert.Equal(name, Assert.Single(JsonFile.Unreadable(_dir)).File);
        Assert.False(File.Exists(Path.Combine(_dir, name)));
        Assert.Equal(0L, Count(table));

        switch (started)
        {
            case Tickets tickets: Assert.Null(tickets.Add(Report("1", Player))); break;
            case PlayerNotes notes: notes.Add(Player, Other, "Mod", "warned"); break;
            case UserPrefs prefs: prefs.SetDiscord(Player, "someone"); break;
            case Loadouts loadouts: Assert.True(loadouts.Add(Player, "Main", new() { Skin(7) })); break;
            case Sessions sessions: sessions.Start(Player, null); break;
            case Jobs jobs: jobs.Add(new Jobs.Job { Kind = "restart", When = "every", Every = 30 }); break;
        }
        Assert.Equal(1L, Count(table));
        Assert.False(File.Exists(Path.Combine(_dir, name)));
        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(_dir, Assert.Single(JsonFile.Unreadable(_dir)).Kept)));

        File.WriteAllText(Path.Combine(_dir, name), "[ also not json");
        Start();
        Assert.Equal(1L, Count(table));
        Assert.False(File.Exists(Path.Combine(_dir, name)));
        Assert.Equal(2, JsonFile.Unreadable(_dir).Count);
    }

    [Fact]
    public void StoreSavesWithoutTouchingTheCopySetAside()
    {
        const string Broken = "{\"76561197960265728\": {";
        File.WriteAllText(Path.Combine(_dir, "users.json"), Broken);
        NewPrefs().SetDiscord(Player, "someone");
        Assert.Equal(Broken, File.ReadAllText(Path.Combine(_dir, Assert.Single(JsonFile.Unreadable(_dir)).Kept)));
        Assert.Equal("someone", NewPrefs().Discord(Player));
    }

    [Fact]
    public void TicketsImportTheirFileAndReadBackAfterARestart()
    {
        DateTimeOffset answered = DateTimeOffset.UtcNow.AddDays(-2);
        Put("tickets.json", new[]
        {
            new Tickets.Ticket
            {
                Id = "a1", Kind = "appeal", SteamId = Player, Name = "Player", TargetSteamId = Player, Text = "Please lift it", Servers = new() { "Surf", "Retakes" },
                Created = answered.AddDays(-1), Status = "REJECTED", HandledBy = "Mod", HandledBySteamId = Other, HandledAt = answered,
                Comments = new() { new("Mod", Other, answered, "Not this time", true), new("Mod", Other, answered.AddMinutes(1), "Staff only", false) }
            },
            new Tickets.Ticket { Id = "r1", Kind = "report", Server = "Surf", SteamId = Other, TargetSteamId = Player, Text = "Aimbot", Reason = "cheating", TargetWasOn = true, Created = answered }
        });
        File.WriteAllText(Path.Combine(_dir, "tickets.json.tmp"), "[{\"id\":");   // A save the old panel didn't finish

        NewTickets();
        AssertImported("tickets.json");

        Tickets.Ticket appeal = NewTickets().Find("a1")!;
        Assert.Equal(new[] { "Surf", "Retakes" }, appeal.Servers);
        Assert.Equal(("REJECTED", "Mod", Other), (appeal.Status, appeal.HandledBy, appeal.HandledBySteamId));
        Assert.Equal(answered.ToUnixTimeMilliseconds(), appeal.HandledAt!.Value.ToUnixTimeMilliseconds());
        Assert.Equal(new[] { ("Not this time", true), ("Staff only", false) }, appeal.Comments.Select(c => (c.Text, c.Public)));
        Tickets.Ticket report = NewTickets().Find("r1")!;
        Assert.Equal(("OPEN", "Surf", "cheating", true), (report.Status, report.Server, report.Reason, report.TargetWasOn));
        Assert.Null(report.HandledAt);
        Assert.Null(report.OutcomeMinutes);
    }

    [Fact]
    public void TicketChangesReadBackAfterARestart()
    {
        Tickets tickets = NewTickets();
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "appeal", SteamId = Player, TargetSteamId = Player, Text = "Please lift it", Servers = new() { "Surf" } }));
        Assert.Null(tickets.Add(Report(Player, "9")));
        Assert.Null(tickets.Add(Report(Other, "9")));
        string appeal = tickets.List("appeal", "all", "").Single().Id;
        string first = tickets.List("report", "all", "").Single(t => t.SteamId == Player).Id;
        string second = tickets.List("report", "all", "").Single(t => t.SteamId == Other).Id;
        Assert.True(tickets.AddComment(appeal, new Tickets.Comment("Mod", "5", DateTimeOffset.UtcNow, "Looking into it", true)));
        Assert.True(tickets.Claim(appeal, "Mod", "5", claim: true));
        Assert.True(tickets.SetStatus(first, "ACCEPTED", "Mod", "5", "Ban", 60, "Surf"));
        Assert.Equal(1, tickets.CloseOthers("9", first, "Mod", "5", "Closed with the other report", null));

        Tickets again = NewTickets();
        Tickets.Ticket a = again.Find(appeal)!;
        Assert.Equal(new[] { "Surf" }, a.Servers);
        Assert.Equal("Looking into it", Assert.Single(a.Comments).Text);
        Assert.Equal(("Mod", "5"), (a.ClaimedBy, a.ClaimedBySteamId));
        Assert.NotNull(a.ClaimedAt);
        Tickets.Ticket answered = again.Find(first)!;
        Assert.Equal(("ACCEPTED", "Ban", (int?)60, "Surf", "5"), (answered.Status, answered.Outcome, answered.OutcomeMinutes, answered.OutcomeServer, answered.HandledBySteamId));
        Tickets.Ticket closed = again.Find(second)!;
        Assert.Equal("CLOSED", closed.Status);
        Assert.False(Assert.Single(closed.Comments).Public);
        Assert.Equal(0, again.Open("report", null, null));
        Assert.Equal(1, again.Open("appeal", null, null));
        // Let go: whoever claimed it
        Assert.True(again.Claim(appeal, "Mod", "5", claim: false));
        Assert.Equal("", NewTickets().Find(appeal)!.ClaimedBySteamId);
    }

    // Answered ones older than the retention (365 days unless the Panel page says otherwise) go with their comments
    [Fact]
    public void PruneDropsOldAnsweredTicketsFromPanelDb()
    {
        DateTimeOffset old = DateTimeOffset.UtcNow.AddDays(-400);
        Put("tickets.json", new[]
        {
            new Tickets.Ticket { Id = "old", Kind = "report", Status = "CLOSED", Created = old, HandledAt = old, Comments = new() { new("Mod", Other, old, "Done", false) } },
            new Tickets.Ticket { Id = "open", Kind = "report", Status = "OPEN", Created = old }
        });
        Tickets tickets = NewTickets();
        Assert.NotNull(tickets.Find("old"));   // Until the next change or cleanup

        tickets.Prune();

        Assert.Null(tickets.Find("old"));
        Assert.Null(NewTickets().Find("old"));
        Assert.NotNull(NewTickets().Find("open"));
        Assert.Equal(0L, Count("tickets_comments"));
    }

    [Fact]
    public void NotesImportTheirFileAndReadBackAfterARestart()
    {
        File.WriteAllText(Path.Combine(_dir, "notes.json"), $$"""{"{{Player}}": [{"id":"a1","at":"2026-12-01T00:00:00Z","bySteamId":"1","byName":"Mod","text":"warned"}]}""");
        PlayerNotes notes = NewNotes();
        AssertImported("notes.json");

        notes.Add(Player, "2", "Admin", "kicked for mic spam", "Surf");

        PlayerNotes again = NewNotes();
        List<PlayerNotes.Note> list = again.For(Player);
        Assert.Equal(("kicked for mic spam", "Surf", "Admin"), (list[0].Text, list[0].Server, list[0].ByName));   // Newest first
        Assert.Equal(("warned", "", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)), (list[1].Text, list[1].Server, list[1].At));   // From before 2.7.0: no server
        Assert.NotNull(again.Delete(Player, "a1", "2", panelAdmin: false));   // Not theirs
        Assert.Null(again.Delete(Player, "a1", "1", panelAdmin: false));
        Assert.Equal(1, NewNotes().Count(Player));
        Assert.Equal(0, NewNotes().Count(Other));
    }

    [Fact]
    public void PrefsImportTheirFileAndReadBackAfterARestart()
    {
        File.WriteAllText(Path.Combine(_dir, "users.json"), $$$"""{"{{{Player}}}": {"discord":"someone","hidden":true}}""");
        UserPrefs prefs = NewPrefs();
        AssertImported("users.json");

        prefs.SetHiddenParts(Player, new() { "country", "discord" });
        prefs.SetBanner(Player, "map:de_dust2");
        prefs.SetBackground(Other, "own:sky.jpg");

        UserPrefs again = NewPrefs();
        Assert.Equal("someone", again.Discord(Player));
        Assert.True(again.IsHidden(Player));
        Assert.False(again.PartOn(Player, "country"));
        Assert.True(again.PartOn(Player, "playtime"));
        Assert.Equal("map:de_dust2", again.Banner(Player));
        Assert.Equal("own:sky.jpg", again.Background(Other));
        // Someone with nothing left set has no row
        again.SetBackground(Other, "");
        Assert.Equal(1L, Count("users"));
        Assert.Equal("", NewPrefs().Background(Other));
    }

    [Fact]
    public void LoadoutsKeepTheirOrderAcrossChangesAndARestart()
    {
        Put("loadouts.json", new Dictionary<string, List<Loadouts.Loadout>> { [Player] = new() { new("a", "First", new() { Skin(7) }), new("b", "Second", new() { Skin(9) }) } });
        Loadouts loadouts = NewLoadouts();
        AssertImported("loadouts.json");

        Assert.True(loadouts.Rename(Player, "b", "Renamed"));
        Assert.True(loadouts.Delete(Player, "a"));
        Loadouts.Skin extras = Skin(1) with { Stickers = "[{\"value\":\"4;0\"}]", Charm = "{\"value\":\"12\"}" };
        Assert.True(loadouts.Add(Player, "Third", new() { extras }));   // After the rest, though "First" went
        Assert.True(loadouts.Update(Player, "b", new() { Skin(4) }));
        Assert.False(loadouts.Delete(Player, "a"));

        List<Loadouts.Loadout> again = NewLoadouts().Of(Player);
        Assert.Equal(new[] { "Renamed", "Third" }, again.Select(l => l.Name));
        Assert.Equal(4, Assert.Single(again[0].Skins).Weapon);
        Assert.Equal(extras, Assert.Single(again[1].Skins));
        // Someone with none left has no rows
        Assert.True(NewLoadouts().Delete(Player, "b"));
        Assert.True(NewLoadouts().Delete(Player, again[1].Id));
        Assert.Empty(NewLoadouts().Of(Player));
        Assert.Equal(0L, Count("loadouts"));
    }

    [Fact]
    public void SessionsImportTheirFileAndReadBackAfterARestart()
    {
        DateTimeOffset seen = DateTimeOffset.UtcNow.AddHours(-1);
        Put("sessions.json", new Dictionary<string, Sessions.Session>
        {
            ["phone"] = new() { SteamId = Player, Browser = "Firefox", System = "Android", Started = seen.AddHours(-1), LastSeen = seen },
            ["idle"] = new() { SteamId = Player, Started = seen.AddDays(-2), LastSeen = seen.AddDays(-2) }
        });
        Sessions sessions = NewSessions();
        AssertImported("sessions.json");

        Assert.True(sessions.Touch("phone", Player));   // Last used over 5 minutes ago: saved
        string here = sessions.Start(Player, "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36");
        Assert.Equal(2L, Count("sessions"));   // The idle one went with it

        Sessions again = NewSessions();
        var list = again.Of(Player);
        Assert.Equal(("Chrome", "Windows"), (list.Single(s => s.Id == here).Session.Browser, list.Single(s => s.Id == here).Session.System));
        Assert.True(DateTimeOffset.UtcNow - list.Single(s => s.Id == "phone").Session.LastSeen < TimeSpan.FromMinutes(1));
        Assert.False(again.Touch("idle", Player));
        Assert.Equal(1, again.End(Player, keep: here));
        Assert.False(NewSessions().Touch("phone", Player));
        Assert.True(NewSessions().Touch(here, Player));
    }

    // A panel nobody signs in to still drops sign-ins gone idle (the sweep, every 30 minutes)
    [Fact]
    public void TheSweepDropsIdleSignIns()
    {
        DateTimeOffset seen = DateTimeOffset.UtcNow;
        Put("sessions.json", new Dictionary<string, Sessions.Session>
        {
            ["phone"] = new() { SteamId = Player, Started = seen, LastSeen = seen },
            ["idle"] = new() { SteamId = Player, Started = seen.AddDays(-2), LastSeen = seen.AddDays(-2) }
        });
        using Sessions sessions = NewSessions();
        Assert.Equal(2L, Count("sessions"));
        sessions.Sweep();
        Assert.Equal(1L, Count("sessions"));
        Assert.Equal("phone", Assert.Single(NewSessions().Of(Player)).Id);
    }

    // Used every few hours, a sign-in still ends 30 days after it began (what the Privacy page says)
    [Fact]
    public void ASignInEndsAfterThirtyDaysHoweverMuchItsUsed()
    {
        var time = new FakeTime();
        using var sessions = new Sessions(new PanelStore(_dir), NullLogger<Sessions>.Instance) { Time = time };
        string id = sessions.Start(Player, null);
        for (int hours = 0; hours < 30 * 24 - 6; hours += 6)
        {
            time.Advance(TimeSpan.FromHours(6));
            Assert.True(sessions.Touch(id, Player));
        }
        time.Advance(TimeSpan.FromHours(6) + TimeSpan.FromMinutes(1));
        Assert.Empty(sessions.Of(Player));
        Assert.False(sessions.Touch(id, Player));
        sessions.Sweep();
        Assert.Equal(0L, Count("sessions"));

        id = sessions.Start(Player, null);   // Unused, it ends sooner
        time.Advance(TimeSpan.FromHours(13) + TimeSpan.FromMinutes(1));
        Assert.False(sessions.Touch(id, Player));
    }

    [Fact]
    public void JobsImportTheirFileAndReadBackAfterARestart()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow, at = now.AddDays(1);
        Put("jobs.json", new[]
        {
            new Jobs.Job { Id = "map", Kind = "map", Fields = new() { ["map"] = "de_dust2" }, Servers = new() { "Surf" }, When = "once", At = at, Next = at, BySteamId = Player, ByName = "Mod", Created = now },
            new Jobs.Job { Id = "done", Kind = "restart", When = "once", Created = now.AddDays(-9), LastRun = now.AddDays(-8), LastResult = "1 of 1 done" },
            new Jobs.Job { Id = "missed", Kind = "restart", When = "once", At = now.AddDays(-1), Created = now.AddDays(-9) }   // Made long ago, for yesterday
        });
        Jobs jobs = NewJobs();
        AssertImported("jobs.json");

        var daily = new Jobs.Job { Kind = "say", Fields = new() { ["text"] = "hi" }, When = "daily", Time = "04:00", Days = new() { DayOfWeek.Monday, DayOfWeek.Sunday }, OnlyWithPlayers = true, BySteamId = Player, ByName = "Mod" };
        jobs.Add(daily);
        jobs.SetPaused("map", true);
        jobs.Ran(daily.Id, now, "1 of 1 done", missed: false);   // A once that ran a week ago goes with it

        Jobs again = NewJobs();
        Assert.Null(again.Find("done"));
        Assert.NotNull(again.Find("missed"));   // Its week starts at its time, so whoever made it sees it was missed
        Jobs.Job map = again.Find("map")!;
        Assert.True(map.Paused);
        Assert.Equal(("de_dust2", "Surf", "Mod"), (map.Fields["map"], Assert.Single(map.Servers), map.ByName));
        Assert.Equal(at.ToUnixTimeMilliseconds(), map.At!.Value.ToUnixTimeMilliseconds());
        Jobs.Job d = again.Find(daily.Id)!;
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Sunday }, d.Days);
        Assert.Equal(("daily", "04:00", true, "1 of 1 done"), (d.When, d.Time, d.OnlyWithPlayers, d.LastResult));
        Assert.Equal(now.ToUnixTimeMilliseconds(), d.LastRun!.Value.ToUnixTimeMilliseconds());
        Assert.NotNull(d.Next);

        again.Remove("map");
        again.Remove("missed");
        Assert.Equal(daily.Id, Assert.Single(NewJobs().List()).Id);
    }

    private const string Player = "76561197960265728", Other = "76561197960265729";

    private Tickets NewTickets() => new(new PanelStore(_dir), NullLogger<Tickets>.Instance);
    private PlayerNotes NewNotes() => new(new PanelStore(_dir), NullLogger<PlayerNotes>.Instance);
    private UserPrefs NewPrefs() => new(new PanelStore(_dir), NullLogger<UserPrefs>.Instance);
    private Loadouts NewLoadouts() => new(new PanelStore(_dir), NullLogger<Loadouts>.Instance);
    private Sessions NewSessions() => new(new PanelStore(_dir), NullLogger<Sessions>.Instance);
    private Jobs NewJobs() => new(new PanelStore(_dir), NullLogger<Jobs>.Instance);

    private static Tickets.Ticket Report(string by, string about) =>
        new() { Kind = "report", Server = "Surf", SteamId = by, TargetSteamId = about, Text = "Aimbot", Reason = "cheating" };

    private static Loadouts.Skin Skin(int weapon) => new(weapon, "t", 44, "0.15", "1", "", false, "AK-47 | Case Hardened", "");

    // An old file, as the store wrote it before panel.db
    private void Put(string name, object value) => File.WriteAllText(Path.Combine(_dir, name), JsonSerializer.Serialize(value, Json));

    // Its records went in, and the file is gone (with the .tmp of a save the old panel didn't finish)
    private void AssertImported(string name)
    {
        Assert.False(File.Exists(Path.Combine(_dir, name)));
        Assert.False(File.Exists(Path.Combine(_dir, name + ".tmp")));
        Assert.Empty(JsonFile.Unreadable(_dir));
    }

    private long Count(string table) => new PanelStore(_dir).Db.Read(c => PanelDb.Scalar<long>(c, null, $"SELECT COUNT(*) FROM {table}"));

    // panel.json holds the admins and server tokens: the panel stops and says what to do, and the file stays as it is
    [Fact]
    public void UnreadablePanelJsonStopsThePanel()
    {
        string path = Path.Combine(_dir, "panel.json");
        File.WriteAllText(path, "{\"admins\": [");
        var error = Assert.Throws<InvalidDataException>(() => new PanelStore(_dir).Current);
        Assert.Contains("panel.json", error.Message);
        Assert.Contains("before-restore", error.Message);
        Assert.Equal("{\"admins\": [", File.ReadAllText(path));
        Assert.Empty(JsonFile.Unreadable(_dir));
    }
}
