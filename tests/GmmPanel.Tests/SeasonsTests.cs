using System.Net.WebSockets;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The hall of fame (Data/Seasons.cs): each month that ends is kept once, its play time counted from the month's start, the
// Rank board as it stands then; a restart neither loses nor repeats a month; ranks no server could read wait for a retry
public sealed class SeasonsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, long> _totals = new();
    private readonly HashSet<string> _hidden = new();
    private Seasons.RankRead _ranks = new(null, false);
    private int _rankReads;

    private const string A = "76561198000000001", B = "76561198000000002", C = "76561198000000003";

    public void Dispose() => TestFolder.Delete(_dir);

    private static DateTimeOffset Utc(int year, int month, int day, int hour = 12) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private PanelStore Store(bool on = true)
    {
        var store = new PanelStore(_dir);
        store.Change(data => data.Integrations["feature:seasons"] = on);
        return store;
    }

    private Seasons New(PanelStore store, TimeZoneInfo? zone = null) => new(store, () => _totals.Select(p => (p.Key, "P" + p.Key[^1], p.Value)).ToList(),
        (top, _) => { _rankReads++; _rankTop = top; return Task.FromResult(_ranks); }, id => _hidden.Contains(id), () => zone ?? TimeZoneInfo.Utc, NullLogger.Instance, _time);
    private int _rankTop;
    private readonly FakeTime _time = new();

    private static Seasons.Winner Rank(int place, string steamId, long points) => new("", Seasons.RankBoard, place, steamId, "P" + steamId[^1], points, "Gold", "12");

    [Fact]
    public async Task AMonthIsKeptOnceWithItsOwnPlayTime()
    {
        PanelStore store = Store();
        Seasons seasons = New(store);
        _totals[A] = 7200;   // Before the month: not counted
        _totals[B] = 0;
        await seasons.TickAsync(Utc(2026, 11, 3));
        _totals[A] += 600;
        _totals[B] += 3600;
        _totals[C] = 30;     // Under a minute: left out
        _ranks = new(new() { Rank(1, B, 5000), Rank(2, A, 4000) }, false);

        await seasons.TickAsync(Utc(2026, 11, 30));   // Still November
        Assert.Empty(seasons.Past(1, 6).Seasons);
        await seasons.TickAsync(Utc(2026, 12, 1, 0));
        await seasons.TickAsync(Utc(2026, 12, 1, 1));

        var (past, total) = seasons.Past(1, 6);
        Assert.Equal(1, total);
        Seasons.Season november = Assert.Single(past);
        Assert.Equal("2026-11", november.Month);
        Assert.Equal(new[] { (B, 1, 3600L), (A, 2, 600L) }, november.Played.Select(w => (w.SteamId, w.Place, w.Value)));
        Assert.Equal(new[] { (B, 1, 5000L, "Gold"), (A, 2, 4000L, "Gold") }, november.Ranks.Select(w => (w.SteamId, w.Place, w.Value, w.Rank)));
        Assert.Equal(1, _rankReads);
    }

    // Back after the month ended: it's kept when the panel starts again, and once only, however often it restarts
    [Fact]
    public async Task ARestartNeitherLosesNorRepeatsAMonth()
    {
        _totals[A] = 100;
        await New(Store()).TickAsync(Utc(2026, 11, 10));
        _totals[A] = 4000;

        await New(Store()).TickAsync(Utc(2026, 11, 20));            // Same month: nothing yet
        Assert.Empty(New(Store()).Past(1, 6).Seasons);
        await New(Store()).TickAsync(Utc(2027, 1, 4));              // Off over the month's end
        await New(Store()).TickAsync(Utc(2027, 1, 5));

        Seasons seasons = New(Store());
        Seasons.Season november = Assert.Single(seasons.Past(1, 6).Seasons);
        Assert.Equal("2026-11", november.Month);
        Assert.Equal(3900, Assert.Single(november.Played).Value);
        Assert.Equal("2027-01", seasons.MonthOf(Utc(2027, 1, 5)));
        Assert.Equal(Utc(2027, 2, 1, 0), seasons.Ends);
    }

    // The clock steps back over a month's end (a machine starting without the network, the time zone changed on the 1st): the
    // month that just began isn't ended after minutes, nor does the one before begin again
    [Fact]
    public async Task AClockGoingBackOverAMonthsEndChangesNothing()
    {
        PanelStore store = Store();
        Seasons seasons = New(store);
        _totals[A] = 1000;
        await seasons.TickAsync(Utc(2026, 11, 3));
        _totals[A] += 3600;
        await seasons.TickAsync(Utc(2026, 12, 1, 0).AddMinutes(5));    // November kept, December begins
        _totals[A] += 600;
        await seasons.TickAsync(Utc(2026, 11, 30, 23));                // Back
        seasons = New(store);
        await seasons.TickAsync(Utc(2026, 11, 30, 23).AddMinutes(1));   // And over a restart
        _totals[A] += 6600;
        await seasons.TickAsync(Utc(2026, 12, 1, 1));
        Assert.Equal(Utc(2027, 1, 1, 0), seasons.Ends);
        await seasons.TickAsync(Utc(2027, 1, 1, 0));

        var past = seasons.Past(1, 6).Seasons;
        Assert.Equal(new[] { ("2026-12", 7200L), ("2026-11", 3600L) }, past.Select(s => (s.Month, Assert.Single(s.Played).Value)));
    }

    // It had been years ahead, and is right now: the months go on from the right one after two days, and what was kept stays
    [Fact]
    public async Task AClockThatWasAheadDoesntStopTheMonths()
    {
        Seasons seasons = New(Store());
        _totals[A] = 0;
        await seasons.TickAsync(Utc(2026, 10, 3));
        _totals[A] = 3600;
        await seasons.TickAsync(Utc(2041, 6, 5));
        await seasons.TickAsync(Utc(2026, 11, 5));
        _time.Advance(TimeSpan.FromDays(1));
        await seasons.TickAsync(Utc(2026, 11, 6));
        Assert.Equal(Utc(2041, 7, 1, 0), seasons.Ends);
        _time.Advance(TimeSpan.FromDays(1));
        await seasons.TickAsync(Utc(2026, 11, 7));
        Assert.Equal(Utc(2026, 12, 1, 0), seasons.Ends);
        _totals[A] += 600;
        await seasons.TickAsync(Utc(2026, 12, 1));
        Assert.Equal(new[] { ("2026-11", 600L), ("2026-10", 3600L) }, seasons.Past(1, 6).Seasons.Select(s => (s.Month, Assert.Single(s.Played).Value)));
    }

    // No server could read the ranks at the month's end: play time is kept then, the Rank board when a server answers
    [Fact]
    public async Task RanksNoServerCouldReadAreReadAgain()
    {
        PanelStore store = Store();
        Seasons seasons = New(store);
        _totals[A] = 0;
        await seasons.TickAsync(Utc(2026, 11, 3));
        _totals[A] = 3600;
        _ranks = new(null, true);
        await seasons.TickAsync(Utc(2026, 12, 1, 0));
        Seasons.Season november = Assert.Single(seasons.Past(1, 6).Seasons);
        Assert.Empty(november.Ranks);
        Assert.Single(november.Played);

        _ranks = new(new() { Rank(1, A, 900) }, false);
        await seasons.TickAsync(Utc(2026, 12, 1, 0).AddMinutes(1));   // Too soon
        Assert.Equal(1, _rankReads);
        await New(store).TickAsync(Utc(2026, 12, 1, 0).AddMinutes(6));   // After a restart too
        Assert.Equal(2, _rankReads);
        Assert.Equal(A, Assert.Single(Assert.Single(seasons.Past(1, 6).Seasons).Ranks).SteamId);
        await New(store).TickAsync(Utc(2026, 12, 2));
        Assert.Equal(2, _rankReads);   // Done: not read again
    }

    // Switched off, nothing's counted; switched on again, the month counts from then
    [Fact]
    public async Task OffCountsNothing()
    {
        PanelStore store = Store();
        Seasons seasons = New(store);
        _totals[A] = 0;
        await seasons.TickAsync(Utc(2026, 11, 3));
        store.Change(data => data.Integrations["feature:seasons"] = false);
        await seasons.TickAsync(Utc(2026, 11, 4));
        Assert.Null(seasons.Ends);
        _totals[A] = 5000;
        store.Change(data => data.Integrations["feature:seasons"] = true);
        await seasons.TickAsync(Utc(2026, 11, 20));
        _totals[A] = 5600;
        await seasons.TickAsync(Utc(2026, 12, 1));
        Assert.Equal(600, Assert.Single(Assert.Single(seasons.Past(1, 6).Seasons).Played).Value);
    }

    // A month ends at the panel's midnight, not UTC's
    [Fact]
    public async Task MonthsEndInThePanelsTimeZone()
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test+3", TimeSpan.FromHours(3), "Test+3", "Test+3");
        Seasons seasons = New(Store(), zone);
        _totals[A] = 0;
        await seasons.TickAsync(Utc(2026, 11, 3));
        _totals[A] = 3600;
        Assert.Equal("2026-12", seasons.MonthOf(new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.Zero), seasons.Ends);
        await seasons.TickAsync(new DateTimeOffset(2026, 11, 30, 20, 59, 0, TimeSpan.Zero));
        Assert.Empty(seasons.Past(1, 6).Seasons);
        await seasons.TickAsync(new DateTimeOffset(2026, 11, 30, 21, 0, 0, TimeSpan.Zero));
        Assert.Equal("2026-11", Assert.Single(seasons.Past(1, 6).Seasons).Month);
    }

    // A profile's badges: their best place each month; hidden profiles aren't on the Hall of fame
    [Fact]
    public async Task APlayersSeasonsAndHiddenProfiles()
    {
        PanelStore store = Store();
        Seasons seasons = New(store);
        _totals[A] = 0;
        _totals[B] = 0;
        await seasons.TickAsync(Utc(2026, 10, 3));
        _totals[A] = 3600;
        _totals[B] = 7200;
        _ranks = new(new() { Rank(1, A, 5000), Rank(2, B, 4000) }, false);
        await seasons.TickAsync(Utc(2026, 11, 1));
        _totals[A] = 3700;
        _totals[B] = 9000;
        _ranks = new(new() { Rank(3, A, 5100) }, false);
        await seasons.TickAsync(Utc(2026, 12, 1));

        var mine = seasons.Of(A);
        Assert.Equal(new[] { ("2026-11", 2), ("2026-10", 1) }, mine.Select(s => (s.Month, s.Place)));
        Assert.Equal(new[] { (Seasons.PlayBoard, 2), (Seasons.RankBoard, 3) }, mine[0].Boards.Select(b => (b.Board, b.Place)));

        _hidden.Add(B);
        var (past, total) = seasons.Past(1, 1);
        Assert.Equal(2, total);
        Assert.Equal("2026-11", Assert.Single(past).Month);
        Assert.DoesNotContain(past[0].Played, w => w.SteamId == B);
        Assert.Equal("2026-10", Assert.Single(seasons.Past(2, 1).Seasons).Month);
    }

    // The month being counted, as it would be kept if it ended now: the top 3 of each board, and the viewer's own
    // play-time place when they're further down; hidden profiles left out
    [Fact]
    public async Task TheMonthBeingCountedShowsItsTop3SoFar()
    {
        const string D = "76561198000000004", E = "76561198000000005";
        PanelStore store = Store();
        Seasons seasons = New(store);
        Assert.Null(await seasons.LiveAsync(Utc(2026, 11, 3)));   // Nothing counted yet
        _totals[A] = 1000;
        await seasons.TickAsync(Utc(2026, 11, 3));
        _totals[A] += 7200;
        _totals[B] = 3600;
        _totals[C] = 600;
        _totals[D] = 120;
        _totals[E] = 9000;
        _hidden.Add(E);
        _ranks = new(new() { Rank(1, B, 5000), Rank(2, A, 4000), Rank(3, C, 3000) }, false);

        Seasons.Live live = (await seasons.LiveAsync(Utc(2026, 11, 10), D))!;
        Assert.Equal("2026-11", live.Month);
        Assert.Equal(Utc(2026, 12, 1, 0), live.Ends);
        Assert.Equal(Seasons.LiveTop, _rankTop);
        Assert.Equal(new[] { (B, 1, "2026-11"), (A, 2, "2026-11"), (C, 3, "2026-11") }, live.Ranks.Select(w => (w.SteamId, w.Place, w.Month)));
        Assert.False(live.RanksWait);
        Assert.Equal(new[] { (A, 1, 7200L), (B, 2, 3600L), (C, 3, 600L) }, live.Played.Select(w => (w.SteamId, w.Place, w.Value)));
        Assert.Equal((D, 4, 120L), (live.Mine!.SteamId, live.Mine.Place, live.Mine.Value));
        Assert.Null((await seasons.LiveAsync(Utc(2026, 11, 10), E))!.Mine);   // Hidden: not on it

        // No server can read the ranks just now: the Rank board waits, play time doesn't
        _ranks = new(null, true);
        live = (await seasons.LiveAsync(Utc(2026, 11, 10)))!;
        Assert.True(live.RanksWait);
        Assert.Empty(live.Ranks);
        Assert.Equal(3, live.Played.Count);

        // The month ended, the tick that keeps it not yet: nothing; switched off: nothing
        Assert.Null(await seasons.LiveAsync(Utc(2026, 12, 1, 0)));
        store.Change(data => data.Integrations["feature:seasons"] = false);
        Assert.Null(await seasons.LiveAsync(Utc(2026, 11, 10)));
    }

    // Its play time is worked out at most once a minute, as the boards are
    [Fact]
    public async Task TheMonthsPlayTimeIsKeptAMinute()
    {
        Seasons seasons = New(Store());
        _totals[A] = 0;
        await seasons.TickAsync(Utc(2026, 11, 3));
        _totals[A] = 600;
        DateTimeOffset at = Utc(2026, 11, 10);
        Assert.Equal(600, Assert.Single((await seasons.LiveAsync(at))!.Played).Value);
        _totals[A] = 1200;
        Assert.Equal(600, Assert.Single((await seasons.LiveAsync(at.AddSeconds(30)))!.Played).Value);
        Assert.Equal(1200, Assert.Single((await seasons.LiveAsync(at.AddSeconds(61)))!.Played).Value);
    }

    [Fact]
    public void TiesShareAPlaceWithinTheTop()
    {
        var placed = Seasons.Placed(new[] { (A, "a", 90L), (B, "b", 90L), (C, "c", 80L), ("4", "d", 70L) }, "2026-11", Seasons.PlayBoard, 3);
        Assert.Equal(new[] { 1, 1, 3 }, placed.Select(w => w.Place));
        Assert.Equal(new[] { 1, 1 }, Seasons.Placed(new[] { (A, "a", 90L), (B, "b", 90L), (C, "c", 80L) }, "2026-11", Seasons.PlayBoard, 1).Select(w => w.Place));
    }

    [Fact]
    public void MonthsAreNamedInTheReadersLanguage()
    {
        string before = Lang.Current;
        try
        {
            Lang.Current = "en";
            Assert.Equal("December 2026", Seasons.Title("2026-12"));
            Lang.Current = "de";
            Assert.Equal("Januar 2027", Seasons.Title("2027-01"));
            Assert.Equal("junk", Seasons.Title("junk"));
        }
        finally { Lang.Current = before; }
    }

    // On with Ranks & missions unless the owner sets it; the Features form saves nothing for a switch left following
    [Fact]
    public void TheHallOfFameFollowsRanksUnlessSet()
    {
        var data = new PanelData();
        Assert.False(Features.On(data, "seasons"));
        data.Integrations["feature:ranks"] = true;
        Assert.True(Features.On(data, "seasons"));
        data.Integrations["feature:seasons"] = false;
        Assert.False(Features.On(data, "seasons"));

        Assert.Null(Features.Saved("seasons", true, id => id == "ranks"));
        Assert.Null(Features.Saved("seasons", false, _ => false));
        Assert.False(Features.Saved("seasons", false, id => id == "ranks"));
        Assert.True(Features.Saved("seasons", true, _ => false));
        Assert.True(Features.Saved("ranks", true, _ => true));
    }

    // Stats' server picker: each K4 database once (servers sharing one are one choice), the site's first; none while only
    // one set has the board, and the K/D and HS% boards only from servers that send them
    [Fact]
    public void ServersWithTheirOwnK4DataArePickedOnce()
    {
        PanelStore store = Store();
        store.Change(data => data.Integrations["feature:ranks"] = true);
        var registry = new AgentRegistry();
        void Add(string name, string database, params string[] lists)
        {
            registry.Claim(name, new AgentConnection(name, new ClientWebSocket(), new HelloMessage { Protocol = 1, Server = name, GmmVersion = "2.7.0" }, "hash"));
            string json = $$"""{"players":0,"maxPlayers":10,"roster":[],"server":{"hostname":"x"},"data":[{"id":"k4system","name":"K4-System","available":true,"database":"{{database}}","lists":[{{string.Join(",", lists.Select(l => $$"""{"id":"{{l}}","label":"x","search":true,"filters":[],"actions":[]}"""))}}]}]}""";
            using var document = JsonDocument.Parse(json);
            registry.Get(name).SetStatus(JsonSerializer.Deserialize<StatusSnapshot>(document.RootElement, AgentProtocol.Json)!, document.RootElement);
        }
        var ranks = new Ranks(registry, store, new UserPrefs(store, NullLogger<UserPrefs>.Instance));

        Add("Deathmatch", "one", "ranks", "statboard", "kdboard", "hsboard");
        Add("Casual", "one", "ranks", "statboard", "kdboard", "hsboard");
        Assert.Empty(ranks.Picks("statboard"));   // One database: no picker
        Assert.True(ranks.HasRates);

        Add("Retakes", "two", "ranks", "statboard");   // An older GameModeManager: no K/D or HS% board
        Assert.Equal(new[] { ("Casual", 2), ("Retakes", 1) }, ranks.Picks("statboard").Select(p => (p.Key, p.Servers.Count)));
        Assert.Empty(ranks.Picks("kdboard"));
        Assert.Equal(new[] { "Casual", "Deathmatch" }, ranks.Groups()[0]);

        store.Change(data => data.Integrations["feature:ranks"] = false);
        Assert.Empty(ranks.Picks("statboard"));
        Assert.False(ranks.HasRates);
    }

    [Fact]
    public void StatsSettingsKeepToTheirChoices()
    {
        Assert.Equal(100, new StatsSettings().Minimum);
        Assert.Equal(10, new StatsSettings().Top);
        Assert.Equal(250, new StatsSettings { MinKills = 250 }.Minimum);
        Assert.Equal(100, new StatsSettings { MinKills = 3 }.Minimum);
        Assert.Equal(10, new StatsSettings { SeasonTop = 1000 }.Top);
    }
}
