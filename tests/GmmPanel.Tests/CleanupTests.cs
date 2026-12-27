using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// What goes with the players Retention forgets, and what would otherwise stay for good (DataCleanup, History.Prune)
public sealed class CleanupTests : IDisposable
{
    private const string Known = "76561197960265728", Forgotten = "76561197960265729", Mod = "76561197960265730";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private History? _history;

    public CleanupTests() => Directory.CreateDirectory(Path.Combine(_dir, "history"));

    public void Dispose()
    {
        _history?.Dispose();
        TestFolder.Delete(_dir);
    }

    private void Put(string file, object value) => File.WriteAllText(Path.Combine(_dir, file), JsonSerializer.Serialize(value, Json));

    private long Rows(PanelStore store, string table) => store.Db.Read(c => PanelDb.Scalar<long>(c, null, $"SELECT COUNT(*) FROM {table}"));

    [Theory]
    [InlineData(30, 1)]
    [InlineData(0, 2)]   // Players are kept for good: so is what's known of them
    public void WhatWasKeptOfAForgottenPlayerGoesWithThem(int playerDays, int left)
    {
        Put("panel.json", new { features = new { }, retention = new { playerDays } });
        Put("history/players.json", new[]
        {
            new History.PlayerRecord { SteamId = Known, Name = "Known", LastSeen = _now, Seconds = 100 },
            new History.PlayerRecord { SteamId = Forgotten, Name = "Forgotten", LastSeen = _now.AddDays(-40), Seconds = 100 }
        });
        Put("notices.json", new Dictionary<string, Notices.Person>
        {
            [Known] = new() { Checked = _now.AddDays(-300), Items = new() { new("a", _now, "ban", "x", "", "", false) } },
            [Forgotten] = new() { Checked = _now.AddDays(-400), Items = new() { new("b", _now.AddDays(-401), "ban", "x", "", "", false) } }
        });
        var store = new PanelStore(_dir);
        var registry = new AgentRegistry();
        _history = new History(store, NullLogger<History>.Instance);
        var tickets = new Tickets(store, NullLogger<Tickets>.Instance);
        var ranks = new Ranks(registry, store, new UserPrefs(store, NullLogger<UserPrefs>.Instance));
        var notices = new Notices(store, new PublicData(registry), tickets, new Vips(registry, store), ranks, new Stores(registry, _history), NullLogger<Notices>.Instance);
        var offences = new Offences(store);
        var seasons = new Seasons(store, _history, ranks, new UserPrefs(store, NullLogger<UserPrefs>.Instance), NullLogger<Seasons>.Instance);
        RuleBook.Rule rule = RuleBook.Read("No cheats | ban 1d")[0];
        foreach (string player in new[] { Known, Forgotten })
        {
            offences.Add(player, rule, "ban", 1440, Mod, "Mod", "Arena");
            store.Db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO seasons_start (steamid, seconds) VALUES (@id, 100)", ("@id", player)));
        }
        store.Db.Write((c, t) => PanelDb.Execute(c, t, "UPDATE offences SET at = @at", ("@at", _now.AddDays(-39).ToUnixTimeMilliseconds())));

        _history.Prune();
        new DataCleanup(store, new AuditLog(store, NullLogger<AuditLog>.Instance), _history, tickets, notices, offences, seasons, NullLogger<DataCleanup>.Instance).Run();

        Assert.Equal(left, _history.All().Count);
        Assert.Single(offences.For(Known));
        Assert.Equal(left - 1, offences.For(Forgotten).Count);
        Assert.Equal(left, Rows(store, "seasons_start"));
        // Notices: a year without using the panel, whatever Retention says
        Assert.Single(notices.For(Known));
        Assert.Empty(notices.For(Forgotten));
        Assert.Equal((1, 1), (Rows(store, "notices"), Rows(store, "notices_items")));
    }

    // A server's map log is kept short as it plays; one no longer on the panel loses its own as its counts go
    [Fact]
    public void ARemovedServersMapsGoWithItsCounts()
    {
        Put("panel.json", new { servers = new[] { new { name = "Surf" } }, retention = new { countDays = 30 } });
        foreach (string server in new[] { "surf", "Gone" })
        {
            Directory.CreateDirectory(Path.Combine(_dir, "history", server));
            File.WriteAllLines(Path.Combine(_dir, "history", server, "maps.jsonl"), new[] { 40, 20 }.Select(days =>
                JsonSerializer.Serialize(new History.MapPlay("de_dust2", "", "", _now.AddDays(-days), _now.AddDays(-days).AddHours(1), 5), Json)));
        }
        _history = new History(new PanelStore(_dir), NullLogger<History>.Instance);
        _history.Prune();
        Assert.Equal(2, _history.RecentMaps("Surf", 10).Count);
        Assert.Equal(_now.AddDays(-20), Assert.Single(_history.RecentMaps("Gone", 10)).Start, TimeSpan.FromSeconds(1));
    }
}
