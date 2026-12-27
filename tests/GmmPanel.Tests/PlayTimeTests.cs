using GmmPanel.Data;
using GmmPanel.Pages;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// How play time is counted (History.Visits.cs), on a clock the test moves: every second goes into the total, the days, the
// maps, the server and the week together and only once, whatever happens on the way: a save in the middle, a normal leave, a
// map change, a dropped link, a server that hangs, a player changing server, the panel stopping or being killed, and a
// clock put right
public sealed class PlayTimeTests : IDisposable
{
    private const string A = "76561197960265728", B = "76561197960265729";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;
    private FakeTime _time = new();
    private TimeZoneInfo _zone = TimeZoneInfo.Utc;

    public PlayTimeTests()
    {
        _store = new PanelStore(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), "{}");
    }

    public void Dispose() => TestFolder.Delete(_dir);

    // The panel started. Left without Dispose, it was killed: nothing it hadn't saved is there for the next one (its timer
    // stands still unless the clock is moved, so a test that starts another doesn't move it for long)
    private History Start() => new(_store, NullLogger<History>.Instance, null, _time, () => _zone);

    // The panel killed (a power cut), then started again on a clock of its own from the same moment
    private History Restart()
    {
        _time = new FakeTime(_time.GetUtcNow());
        return Start();
    }

    private static StatusSnapshot Status(string map, params string[] players) => new()
    {
        Players = players.Length, MaxPlayers = 10, Map = new NamedItem { Name = map, DisplayName = map + " label" },
        Roster = players.Select(id => new RosterEntry { SteamId = id, Name = "P" + id[^2..] }).ToList()
    };

    private static TimeSpan Sec(double seconds) => TimeSpan.FromSeconds(seconds);
    private static TimeSpan Min(double minutes) => TimeSpan.FromMinutes(minutes);

    // A server's statuses for a while, one now and then every 30 seconds as they come, the last one at the end
    private void Play(History history, string server, TimeSpan time, string map, params string[] players)
    {
        history.OnStatus(server, Status(map, players));
        for (TimeSpan left = time; left > TimeSpan.Zero; left -= Sec(30))
        {
            _time.Advance(left < Sec(30) ? left : Sec(30));
            history.OnStatus(server, Status(map, players));
        }
    }

    // Every place a player's time is kept says the same: their total, their days, their maps, their servers, the week's and
    // the boards. Their total, then
    private static long Time(History history, string steamId, bool allThisWeek = true)
    {
        History.PlayerRecord record = history.Player(steamId)!;
        long total = history.Seconds(record);
        Assert.Equal(total, history.DaysOf(steamId, new DateOnly(2020, 1, 1)).Values.Sum());
        Assert.Equal(total, history.MapsOf(steamId, 50).Sum(m => m.Seconds));
        Assert.Equal(total, history.ServersByTime(record).Sum(s => s.Seconds));
        Assert.Equal(total, history.Board(false, _ => false).SingleOrDefault(x => x.Player.SteamId == steamId).Value);
        long week = history.WeekSeconds(record);
        Assert.Equal(week, history.Board(true, _ => false).SingleOrDefault(x => x.Player.SteamId == steamId).Value);
        if (allThisWeek)
            Assert.Equal(total, week);
        return total;
    }

    private static int Visits(History history, string steamId) => history.Player(steamId)!.Sessions;

    // ---------- Saves, and what a kill loses ----------

    // Saves on the way (every 2 minutes) don't change the sum, and parts of a second aren't lost between them
    [Fact]
    public void SavesOnTheWayAddUpToTheWholeVisit()
    {
        History history = Start();
        history.OnStatus("Main", Status("de_dust2", A));
        for (int i = 0; i < 120; i++)
        {
            _time.Advance(Sec(30.4));
            history.OnStatus("Main", Status(i < 50 ? "de_dust2" : "de_mirage", A));
        }
        _time.Advance(Sec(12.1));
        history.Save();
        Assert.Equal(3660, Time(history, A));      // 120 × 30.4 + 12.1 = 3660.1
        _time.Advance(Sec(18.3));
        Assert.Equal(3678, Time(history, A));      // Still on: what's played since the save shows too
        history.OnStatus("Main", Status("de_mirage"));   // Left
        Assert.Equal(3678, Time(history, A));
        history.Dispose();

        using History again = Restart();
        Assert.Equal(3678, Time(again, A));
        Assert.Equal(1, Visits(again, A));
        Assert.Equal(new[] { ("de_mirage", 2128L), ("de_dust2", 1550L) }, again.MapsOf(A, 5).Select(m => (m.Map, m.Seconds)));   // 51 × 30.4 = 1550.4
        Assert.Equal("de_dust2 label", again.MapsOf(A, 5)[1].Label);
    }

    // Killed in the middle of a visit: only the time since the last save is missing, from every sum alike, and the visit and
    // the map go on when they're still there after the start
    [Fact]
    public void AKillLosesOnlyTheTimeSinceTheLastSave()
    {
        History killed = Start();
        DateTimeOffset began = _time.GetUtcNow();
        Play(killed, "Main", Min(11.5), "de_dust2", A, B);   // Saved at 1, 3, 5, 7, 9 and 11 minutes
        Assert.Equal(690, Time(killed, A));

        using History history = Restart();
        Assert.Equal(660, Time(history, A));
        Assert.Equal(660, Time(history, B));
        History.MapPlay play = Assert.Single(history.RecentMaps("Main", 5));
        Assert.Equal((began, began + Min(11), 2), (play.Start, play.End, play.Peak));
        Assert.Null(history.OnlineNow(A));

        _time.Advance(Min(1));
        Play(history, "Main", Min(4), "de_dust2", A);
        Assert.Equal(660 + 240, Time(history, A));
        Assert.Equal((1, 1), (Visits(history, A), Visits(history, B)));
        Assert.Equal(("Main", began), history.OnlineNow(A));   // On since they came, not since the panel's start
        play = Assert.Single(history.RecentMaps("Main", 5));
        Assert.Equal((began, null, 2), (play.Start, play.End, play.Peak));
        Assert.Equal(1, Assert.Single(history.MapTotals()).Plays);
    }

    // A save the database couldn't take loses nothing and adds nothing twice
    [Fact]
    public void AFailedSaveIsMadeUpByTheNext()
    {
        using History history = Start();
        history.OnStatus("Main", Status("de_dust2", A));
        _time.Advance(Sec(50));
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, "ALTER TABLE history_player_maps RENAME TO away"));
        Assert.ThrowsAny<Exception>(history.Save);
        Assert.Equal(0L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM history_players")));   // All of it or nothing
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, "ALTER TABLE away RENAME TO history_player_maps"));
        Assert.Equal(50, Time(history, A));
        _time.Advance(Sec(5));
        history.Save();
        history.Save();
        Assert.Equal(55, Time(history, A));
        using History again = Restart();
        Assert.Equal(55, Time(again, A));
        Assert.Single(again.RecentMaps("Main", 5));
    }

    // ---------- The same visit, or another ----------

    // The link dropping (a tunnel's hiccup, a plugin reload) and the panel updating don't make another visit, nor another play
    // of the map. The time nobody saw isn't counted
    [Fact]
    public void AVisitGoesOnOverDroppedLinksAndARestart()
    {
        History history = Start();
        DateTimeOffset began = _time.GetUtcNow();
        Play(history, "Main", Min(5), "de_dust2", A);
        for (int drop = 0; drop < 4; drop++)
        {
            history.OnOffline("Main");
            Assert.Null(history.OnlineNow(A));
            _time.Advance(Sec(40));
            Play(history, "Main", Min(5), "de_dust2", A);
        }
        history.Dispose();   // An update
        history = Restart();
        _time.Advance(Min(2));
        Play(history, "Main", Min(5), "de_dust2", A);

        Assert.Equal(1, Visits(history, A));
        Assert.Equal(6 * 300, Time(history, A));
        Assert.Equal(("Main", began), history.OnlineNow(A));
        Assert.Equal((began, null), (Assert.Single(history.RecentMaps("Main", 5)).Start, history.RecentMaps("Main", 5)[0].End));
        history.Dispose();
        using History last = Restart();
        Assert.Equal(6 * 300, Time(last, A));
    }

    [Fact]
    public void AwayForLongerIsAnotherVisit()
    {
        using History history = Start();
        Play(history, "Main", Min(5), "de_dust2", A, B);
        Play(history, "Main", Min(2.5), "de_dust2", B);       // A's game crashed: back within 3 minutes
        Play(history, "Main", Min(5), "de_dust2", A, B);
        Assert.Equal((1, 1), (Visits(history, A), Visits(history, B)));
        Play(history, "Main", Min(4), "de_dust2", B);
        Play(history, "Main", Min(1), "de_dust2", A, B);
        Assert.Equal((2, 1), (Visits(history, A), Visits(history, B)));
        history.OnOffline("Main");
        _time.Advance(Min(3.5));
        Play(history, "Main", Min(1), "de_dust2", A, B);
        Assert.Equal((3, 2), (Visits(history, A), Visits(history, B)));
        Assert.Equal(2, history.RecentMaps("Main", 5).Count);
        // Another server is another visit
        history.OnStatus("Main", Status("de_dust2"));
        Play(history, "Surf", Min(1), "surf_ski", A);
        Assert.Equal(4, Visits(history, A));
        Time(history, A);
    }

    // A panel off for longer than that: the visit was over
    [Fact]
    public void AfterALongStopItsAnotherVisit()
    {
        History history = Start();
        Play(history, "Main", Min(5), "de_dust2", A);
        history.Dispose();
        _time.Advance(Min(4));
        using History again = Restart();
        Play(again, "Main", Min(1), "de_dust2", A);
        Assert.Equal((2, 360), (Visits(again, A), Time(again, A)));
        Assert.Equal(2, again.RecentMaps("Main", 5).Count);
    }

    // On one server, then seen on another before the first noticed them leave (it can take a game server half a minute): no
    // second counts on both
    [Fact]
    public void ChangingServerNeverCountsTwice()
    {
        using History history = Start();
        Play(history, "Main", Min(5), "de_dust2", A);
        _time.Advance(Sec(10));
        history.OnStatus("Surf", Status("surf_ski", A));        // 5:10
        _time.Advance(Sec(20));
        history.OnStatus("Main", Status("de_dust2", A));         // Still listed there
        Assert.Equal("Surf", history.OnlineNow(A)?.Server);
        _time.Advance(Sec(10));
        history.Save();
        history.OnStatus("Surf", Status("surf_ski", A));
        _time.Advance(Sec(20));
        history.OnStatus("Main", Status("de_dust2"));            // Gone from there now
        _time.Advance(Sec(10));
        history.OnStatus("Surf", Status("surf_ski", A));        // 6:10
        Assert.Equal(370, Time(history, A));
        Assert.Equal(new[] { ("Main", 310L), ("Surf", 60L) }, history.ServersByTime(history.Player(A)!));
        Assert.Equal(2, Visits(history, A));

        // Listed on both, and gone from the newer one: the older counts again from there
        history.OnStatus("Main", Status("de_dust2", A));
        Assert.Equal("Main", history.OnlineNow(A)?.Server);
        _time.Advance(Sec(30));
        history.OnStatus("Main", Status("de_dust2"));
        _time.Advance(Sec(30));
        history.OnStatus("Surf", Status("surf_ski", A));
        Assert.Equal(370 + 60, Time(history, A));
        Assert.Equal(new[] { ("Main", 340L), ("Surf", 90L) }, history.ServersByTime(history.Player(A)!));
    }

    // Stats' Maps board: a server standing empty plays nothing
    [Fact]
    public void AnEmptyServersMapIsntPlayed()
    {
        using History history = Start();
        Play(history, "Main", TimeSpan.FromHours(20), "de_nuke");
        Play(history, "Main", Min(20), "de_dust2", A);
        Play(history, "Main", TimeSpan.FromHours(3), "de_nuke");
        History.MapTotal played = Assert.Single(history.MapTotals());
        Assert.Equal(("de_dust2", 1), (played.Map, played.Plays));
        Assert.InRange(played.Seconds, 1200, 1230);
    }

    private static StatusSnapshot In(string mode, StatusSnapshot status)
    {
        status.Mode = new NamedItem { Name = mode, DisplayName = mode };
        return status;
    }

    // One player for 3 minutes and an empty night isn't a night's play: not on Stats' Maps board, in Top maps nor in the order
    // of the modes, while the server stands empty, once its map is over and after a restart
    [Fact]
    public void TheHoursAfterTheLastPlayerLeavesArentPlayed()
    {
        History history = Start();
        DateTimeOffset began = _time.GetUtcNow();
        void On(string mode, string map, TimeSpan time, params string[] players)
        {
            history.OnStatus("Main", In(mode, Status(map, players)));
            for (TimeSpan left = time; left > TimeSpan.Zero; left -= Min(1))
            {
                _time.Advance(Min(1));
                history.OnStatus("Main", In(mode, Status(map, players)));
            }
        }
        void Check(params (string Map, string Mode, long Seconds)[] expected)
        {
            Assert.Equal(expected.Select(e => (e.Map, e.Seconds)), history.MapTotals().OrderByDescending(m => m.Seconds).Select(m => (m.Map, m.Seconds)));
            Assert.Equal(expected.Select(e => (e.Map, e.Seconds)), history.TopMaps(new[] { "Main" }, began, 5).Select(m => (m.Map, m.Seconds)));
            Assert.Equal(expected.Select(e => (e.Mode, e.Seconds)), history.ModeTimes(new[] { "Main" }).OrderByDescending(m => m.Value).Select(m => (m.Key, m.Value)));
        }

        On("Casual", "de_dust2", Min(3), A);
        On("Casual", "de_dust2", TimeSpan.FromHours(6));
        Check(("de_dust2", "Casual", 180));
        history.Dispose();   // An update in the night
        history = Restart();
        On("Casual", "de_dust2", TimeSpan.FromHours(4));
        On("Casual", "de_dust2", Min(2), B);
        Check(("de_dust2", "Casual", 300));
        Assert.Equal(1, Assert.Single(history.MapTotals()).Plays);

        On("Retakes", "de_mirage", Min(20), A, B);
        On("Retakes", "de_mirage", TimeSpan.FromHours(1));
        Check(("de_mirage", "Retakes", 1200), ("de_dust2", "Casual", 300));
        history.Dispose();
        history = Restart();
        Check(("de_mirage", "Retakes", 1200), ("de_dust2", "Casual", 300));
        history.Dispose();
    }

    // A server's statuses for a while in a mode, one a minute
    private void On(History history, string mode, string map, TimeSpan time, params string[] players)
    {
        history.OnStatus("Main", In(mode, Status(map, players)));
        for (TimeSpan left = time; left > TimeSpan.Zero; left -= Min(1))
        {
            _time.Advance(Min(1));
            history.OnStatus("Main", In(mode, Status(map, players)));
        }
    }

    // Another mode on the same map is a play of its own, from when it came: its line in Recent maps, its hours, one more time
    // for the map. The players' own time goes on as it was
    [Fact]
    public void AnotherModeOnTheSameMapIsAPlayOfItsOwn()
    {
        History history = Start();
        DateTimeOffset began = _time.GetUtcNow(), changed = began + Min(30);
        On(history, "Casual", "de_dust2", Min(30), A);
        On(history, "Retakes", "de_dust2", Min(20), A, B);
        void Check(bool on)
        {
            Assert.Equal(new[] { ("Retakes", changed, on ? null : (DateTimeOffset?)changed + Min(20), 2, 1200L), ("Casual", began, changed, 1, 1800L) },
                history.RecentMaps("Main", 9).Select(m => (m.Mode, m.Start, m.End, m.Peak, m.Seconds ?? 0)));
            Assert.Equal(new[] { ("Casual", 1800L), ("Retakes", 1200L) }, history.ModeTimes(new[] { "Main" }).OrderBy(m => m.Key).Select(m => (m.Key, m.Value)));
            History.MapTotal map = Assert.Single(history.MapTotals());
            Assert.Equal((3000L, 2, 2), (map.Seconds, map.Plays, map.Peak));
        }
        Check(on: true);
        Assert.Equal(3000, Time(history, A));
        history.Dispose();
        history = Restart();
        Check(on: false);
        On(history, "Retakes", "de_dust2", Min(10), A, B);   // Back within a moment: the same play goes on
        Assert.Equal(new[] { 1800L, 1800L }, history.RecentMaps("Main", 9).Select(m => m.Seconds ?? 0));
        history.Dispose();
    }

    // GameModeManager runs the new mode's cfg just before it changes the map, and a server that starts may say another mode
    // before its map's cfg has run: neither is a play
    [Fact]
    public void AModeSaidForAMomentIsntAPlay()
    {
        using History history = Start();
        On(history, "Casual", "de_dust2", Min(10), A);
        On(history, "Retakes", "de_dust2", Min(1), A);
        On(history, "Retakes", "de_mirage", Min(10), A);
        Assert.Equal(new[] { ("de_mirage", "Retakes", 600L), ("de_dust2", "Casual", 660L) }, history.RecentMaps("Main", 9).Select(m => (m.Map, m.Mode, m.Seconds ?? 0)));

        On(history, "Surf", "de_mirage", Min(1), A);   // Taken back
        On(history, "Retakes", "de_mirage", Min(5), A);
        Assert.Equal(2, history.RecentMaps("Main", 9).Count);

        On(history, "Casual", "de_nuke", Min(1), A);
        On(history, "Surf", "de_nuke", Min(10), A);
        Assert.Equal(("de_nuke", "Surf", 660L), history.RecentMaps("Main", 1).Select(m => (m.Map, m.Mode, m.Seconds ?? 0)).Single());

        On(history, "", "de_nuke", Min(10), A);   // An agent that says no mode
        Assert.Equal(3, history.RecentMaps("Main", 9).Count);
    }

    // When a map was last played is when someone was last on, not when the empty server left it hours later
    [Fact]
    public void AMapWasLastPlayedWhenSomeoneWasLastOn()
    {
        History history = Start();
        DateTimeOffset began = _time.GetUtcNow();
        Play(history, "Main", Min(20), "de_dust2", A);
        DateTimeOffset left = _time.GetUtcNow();
        Assert.Equal(left, Assert.Single(history.MapTotals()).Last);
        Play(history, "Main", TimeSpan.FromHours(3), "de_dust2");
        Assert.Equal(left, Assert.Single(history.MapTotals()).Last);
        history.Dispose();
        history = Restart();
        Play(history, "Main", TimeSpan.FromHours(3), "de_dust2");
        Play(history, "Main", Min(5), "de_mirage");
        Assert.Equal(left, Assert.Single(history.MapTotals()).Last);
        Assert.Equal(left, Assert.Single(history.TopMaps(new[] { "Main" }, began, 5)).Last);
        Assert.Equal(new DateTimeOffset?[] { null, left }, history.RecentMaps("Main", 9).Select(m => m.LastOn));   // Nobody on Mirage
        history.Dispose();
    }

    // Top maps of a week, of a map that was on when it began: only what was played since, to the 5 minutes of the player counts
    [Fact]
    public void AWeeksTopMapsLeaveOutWhatWasPlayedBefore()
    {
        using History history = Start();
        Play(history, "Main", TimeSpan.FromHours(5), "de_dust2", A);
        Play(history, "Main", TimeSpan.FromHours(2), "de_dust2");
        DateTimeOffset monday = _time.GetUtcNow();
        Play(history, "Main", TimeSpan.FromHours(8), "de_dust2");
        Assert.Empty(history.TopMaps(new[] { "Main" }, monday, 5));
        Play(history, "Main", TimeSpan.FromHours(1), "de_dust2", B);
        Assert.InRange(Assert.Single(history.TopMaps(new[] { "Main" }, monday, 5)).Seconds, 3300, 3900);
        Play(history, "Main", Min(20), "de_mirage", B);
        Assert.Equal(new[] { "de_dust2", "de_mirage" }, history.TopMaps(new[] { "Main" }, monday, 5).Select(m => m.Map));
        Assert.Equal(6 * 3600, history.MapTotals().Single(m => m.Map == "de_dust2").Seconds);
    }

    // An older panel's map log has only when each play began and ended: the player counts of that time say how much of it
    // someone was on, and the rest of the play stays as it was. Without counts it's none, not the whole night
    [Fact]
    public void OlderPlaysGetTheirTimeFromThePlayerCounts()
    {
        History history = Start();
        Play(history, "Main", TimeSpan.FromHours(2), "de_nuke", A);
        DateTimeOffset kept = _time.GetUtcNow();
        Play(history, "Main", TimeSpan.FromHours(3), "de_dust2", A, B);
        Play(history, "Main", TimeSpan.FromHours(10), "de_dust2");
        Play(history, "Main", TimeSpan.FromHours(4), "de_mirage", A);
        Play(history, "Main", TimeSpan.FromHours(1), "de_inferno");
        history.Dispose();
        var before = history.RecentMaps("Main", 9).Select(m => m with { Seconds = null, LastOn = null }).ToList();
        _store.Db.Write((c, t) =>
        {
            PanelDb.Execute(c, t, "ALTER TABLE history_maps DROP COLUMN seconds; ALTER TABLE history_maps DROP COLUMN last_on");
            PanelDb.Execute(c, t, "UPDATE schema SET version = 4 WHERE store = 'history'");
            PanelDb.Execute(c, t, "DELETE FROM history_counts WHERE at < @kept", ("@kept", kept.AddMinutes(-15).ToUnixTimeMilliseconds()));
        });

        using History after = Restart();
        Assert.Equal(before, after.RecentMaps("Main", 9).Select(m => m with { Seconds = null, LastOn = null }));
        var totals = after.MapTotals().ToDictionary(m => m.Map);
        Assert.Equal(new[] { "de_dust2", "de_mirage", "de_nuke" }, totals.Keys.Order());
        Assert.InRange(totals["de_dust2"].Seconds, 3 * 3600 - 600, 3 * 3600 + 600);
        Assert.InRange(totals["de_mirage"].Seconds, 4 * 3600 - 600, 4 * 3600 + 600);
        Assert.InRange(totals["de_nuke"].Seconds, 0, 20 * 60);
        // When someone was last on, by the same counts
        Assert.InRange(totals["de_dust2"].Last, kept + TimeSpan.FromHours(3) - Min(10), kept + TimeSpan.FromHours(3) + Min(10));
        Assert.Equal("de_mirage", after.TopMaps(new[] { "Main" }, kept, 1).Single().Map);
    }

    // ---------- A server that goes, or hangs ----------

    // Its map ends with its last status, not when it's back hours later
    [Fact]
    public void AMapIsntPlayedWhileItsServerIsOffline()
    {
        using History history = Start();
        DateTimeOffset began = _time.GetUtcNow();
        Play(history, "Main", Min(20), "de_dust2", A);
        _time.Advance(Sec(15));
        history.OnOffline("Main");
        Assert.Equal(20 * 60 + 15, Time(history, A));   // On until the link ended
        _time.Advance(TimeSpan.FromHours(9));
        History.MapPlay play = Assert.Single(history.RecentMaps("Main", 5));
        Assert.Equal((began, began + Min(20)), (play.Start, play.End));
        Assert.Equal(1200, Assert.Single(history.MapTotals()).Seconds);
        Assert.Equal(1200, Assert.Single(history.TopMaps(new[] { "Main" }, began, 5)).Seconds);

        Play(history, "Main", Min(10), "de_dust2", A);
        Assert.Equal((1800, 2), (Assert.Single(history.MapTotals()).Seconds, history.MapTotals()[0].Plays));
        Assert.Equal(1215 + 600, Time(history, A));
    }

    // Its link stays but it says nothing (the game hangs): time stops counting 3 minutes in
    [Fact]
    public void AServerThatGoesQuietStopsCounting()
    {
        using History history = Start();
        Play(history, "Main", Min(10), "de_dust2", A);
        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(13 * 60, Time(history, A));
        Play(history, "Main", Min(10), "de_dust2", A);
        Assert.Equal(23 * 60, Time(history, A));
        Assert.Equal(2, Visits(history, A));
        Assert.Equal(20 * 60, history.MapTotals()[0].Seconds);
    }

    // ---------- A clock that's wrong ----------

    // The clock put right under someone's feet, forward or back, is nobody's play time, and what's measured in minutes goes on
    [Fact]
    public void AClockPutRightAddsNoTimeAndTakesNone()
    {
        using History history = Start();
        Play(history, "Main", Min(10), "de_dust2", A);
        _time.SetClock(_time.GetUtcNow().AddHours(7));   // It started on an old date
        Play(history, "Main", Min(10), "de_dust2", A);
        Assert.Equal(1200, Time(history, A));
        Assert.Equal(1200, Assert.Single(history.MapTotals()).Seconds);
        Assert.Equal(_time.GetUtcNow() - Min(20), history.OnlineNow(A)?.Since);

        _time.SetClock(_time.GetUtcNow().AddHours(-1));
        DateTimeOffset back = _time.GetUtcNow();
        Play(history, "Main", Min(20), "de_dust2", A);
        Assert.Equal(2400, Time(history, A));
        Assert.Equal(1, Visits(history, A));
        Assert.Equal(2400, history.MapTotals()[0].Seconds);
        Assert.Equal(4, history.Counts("Main", back).Count(c => c.At <= back + Min(20)));   // A sample every 5 minutes all the same

        // The places are worked out again a minute later, though the clock went back
        Assert.Equal(1, history.Place(A, false, KeepAll));
        _time.SetClock(_time.GetUtcNow().AddHours(-3));
        Play(history, "Main", Min(2), "de_dust2", B);
        Assert.Equal(2, history.Place(B, false, KeepAll));
    }

    private static readonly Func<string, bool> KeepAll = _ => false;

    // Back over a Monday (the clock corrected, the panel's time zone changed): the week that began keeps its time and goes on
    [Fact]
    public void AClockGoingBackOverAMondayKeepsTheWeek()
    {
        _time = new FakeTime(new DateTimeOffset(2026, 1, 12, 0, 30, 0, TimeSpan.Zero));   // Monday, half an hour in
        using History history = Start();
        Play(history, "Main", Min(10), "de_dust2", A);
        _time.SetClock(_time.GetUtcNow().AddHours(-2));   // Sunday again
        Play(history, "Main", Min(10), "de_dust2", A);
        _time.SetClock(_time.GetUtcNow().AddHours(4));
        Play(history, "Main", Min(5), "de_dust2", A);
        Assert.Equal(1500, Time(history, A, allThisWeek: false));
        Assert.Equal(900, history.WeekSeconds(history.Player(A)!));   // Without the 10 minutes dated Sunday
        // A week from the far future (the clock was years ahead once) doesn't stay
        _time.SetClock(new DateTimeOffset(2041, 6, 5, 12, 0, 0, TimeSpan.Zero));
        Play(history, "Main", Min(1), "de_dust2", A);
        history.Save();
        Assert.Equal("2041-W23", history.Player(A)!.Week);
        _time.SetClock(new DateTimeOffset(2026, 1, 14, 12, 0, 0, TimeSpan.Zero));
        Play(history, "Main", Min(1), "de_dust2", A);
        Assert.Equal(60, history.WeekSeconds(history.Player(A)!));
    }

    // Anything in any order, many times over: at every step the sums agree, nobody has more time than has passed, none is lost
    // but what a kill takes, and a map's plays never overlap
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void WhateverHappensTheSumsAgree(int seed)
    {
        var random = new Random(seed);
        string[] players = { A, B, "76561197960265730" }, servers = { "Main", "Surf" }, maps = { "de_dust2", "de_mirage", "surf_ski" };
        History history = Start();
        TimeSpan passed = TimeSpan.Zero;
        var saved = players.ToDictionary(p => p, _ => 0L);
        for (int step = 0; step < 400; step++)
        {
            TimeSpan wait = Sec(random.Next(4) == 0 ? random.Next(1, 400) : random.NextDouble() * 35);
            _time.Advance(wait);
            passed += wait;
            string server = servers[random.Next(servers.Length)];
            bool killed = false;
            switch (random.Next(20))
            {
                case 0: history.OnOffline(server); break;
                case 1: history.Save(); break;
                case 2: _time.SetClock(_time.GetUtcNow().AddMinutes(random.Next(-90, 90))); break;
                case 3: history.Dispose(); history = Restart(); break;
                case 4:
                    history.Save();
                    saved = players.ToDictionary(p => p, p => history.Player(p) is { } r ? history.Seconds(r) : 0);
                    _time.Advance(Sec(50));
                    passed += Sec(50);
                    history = Restart();
                    killed = true;
                    break;
                default:
                    history.OnStatus(server, Status(maps[random.Next(10) == 0 ? random.Next(maps.Length) : server == "Main" ? 0 : 2], players.Where(_ => random.Next(3) > 0).ToArray()));
                    break;
            }
            foreach (string id in players)
                if (history.Player(id) is { } record)
                {
                    long time = Time(history, id, allThisWeek: false);
                    Assert.True(time >= saved[id] && (!killed || time <= saved[id] + 50), $"Step {step}: {time} s, {saved[id]} s before");
                    Assert.InRange(time, 0, (long)passed.TotalSeconds);
                    saved[id] = time;
                }
            foreach (string on in servers)
            {
                var plays = history.RecentMaps(on, 500);
                long ran = plays.Sum(m => (long)((m.End ?? _time.GetUtcNow()) - m.Start).TotalSeconds);
                Assert.InRange(ran, 0, (long)passed.TotalSeconds);
                Assert.All(plays, m => Assert.InRange(m.Seconds ?? -1, 0, (long)((m.End ?? _time.GetUtcNow()) - m.Start).TotalSeconds + 1));
            }
        }
        history.Dispose();
    }

    // ---------- This week ----------

    private static TimeZoneInfo Zone(string id, double hours, DateTime? summerFrom = null)
    {
        if (summerFrom == null)
            return TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(hours), id, id);
        // An hour ahead from the last Sunday in March to the last in October, at 2 in the morning
        return TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(hours), id, id, id + "+", new[]
        {
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday))
        });
    }

    // The week begins at the panel's own Monday midnight, wherever that is: on the boards, on profiles and on a server's page
    // alike, and over a clock change that Sunday
    [Theory]
    [InlineData(0, false, "2026-01-12")]
    [InlineData(10, false, "2026-01-12")]
    [InlineData(-6, false, "2026-01-12")]
    [InlineData(5.75, false, "2026-01-12")]
    [InlineData(1, true, "2026-03-30")]     // Clocks went forward the day before
    [InlineData(1, true, "2026-10-26")]     // And back
    [InlineData(-11, false, "2027-01-04")]   // The ISO year's edge: Sunday the 3rd is still in 2026's week 53
    public void TheWeekBeginsOnThePanelsMonday(double hours, bool summer, string monday)
    {
        _zone = Zone($"Test/{hours}{summer}", hours, summer ? DateTime.MinValue : null);
        DateOnly day = DateOnly.Parse(monday);
        DateTimeOffset midnight = PanelTime.FromLocal(day.ToDateTime(TimeOnly.MinValue), _zone);
        _time = new FakeTime(midnight.AddMinutes(-20));
        using History history = Start();
        Play(history, "Main", Min(15), "de_dust2", A);
        Assert.Equal(900, history.WeekSeconds(history.Player(A)!));                          // Still last week's
        Play(history, "Main", Min(15), "de_dust2", A, B);                                    // 5 minutes before midnight, 10 after

        Assert.Equal(1800, Time(history, A, allThisWeek: false));
        Assert.Equal(600, history.WeekSeconds(history.Player(A)!));
        Assert.Equal(600, history.WeekSeconds(history.Player(B)!));
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _zone).DateTime);
        Assert.Equal(new[] { 600L, 600L }, history.TopOn("Main", Graph.FirstOfWeeks(today, 1), 5, KeepAll).Select(t => t.Seconds));
        Assert.Equal(new[] { 600L, 600L }, history.TopThisWeek(5, KeepAll).Select(t => t.Seconds));
        history.Save();
        Assert.Equal((PanelTime.WeekOf(day), 600L), (history.Player(A)!.Week, history.Player(A)!.WeekSeconds));

        // The week is over a week later, to the minute
        _time = new FakeTime(PanelTime.FromLocal(day.AddDays(7).ToDateTime(TimeOnly.MinValue), _zone).AddMinutes(-1));
        using History sunday = Start();
        Assert.Equal(600, sunday.WeekSeconds(sunday.Player(A)!));
        _time.Advance(Min(1));
        Assert.Equal(0, sunday.WeekSeconds(sunday.Player(A)!));
    }

    // Nobody is the player of the week with "0 minutes": a new site, or just after the week begins
    [Fact]
    public void TheWeeksTopIsForAtLeastAMinute()
    {
        using History history = Start();
        Play(history, "Main", Sec(59), "de_dust2", A);
        Assert.Empty(history.TopThisWeek(3, KeepAll));
        Play(history, "Main", Sec(60), "de_dust2", A, B);
        history.OnStatus("Main", Status("de_dust2"));
        Assert.Equal(new[] { (A, 119L), (B, 60L) }, history.TopThisWeek(3, KeepAll).Select(t => (t.Player.SteamId, t.Seconds)));
    }

    // What an older panel saved for the week, by its name, still counts
    [Fact]
    public void AWeekSavedBeforeGoesOn()
    {
        Assert.Equal("2026-W02", PanelTime.WeekOf(new DateOnly(2026, 1, 5)));
        Assert.Equal("2026-W53", PanelTime.WeekOf(new DateOnly(2027, 1, 3)));
        using (Start()) { }
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO history_players (steamid, name, names, first_seen, last_seen, seconds, sessions, servers, server_seconds, week, week_seconds, country) "
            + "VALUES (@s, 'A', '[\"A\"]', 0, 0, 5000, 3, '[\"Main\"]', '{\"Main\":5000}', '2026-W02', 700, '')", ("@s", A)));
        using History history = Start();
        Assert.Equal(700, history.WeekSeconds(history.Player(A)!));
        Play(history, "Main", Min(1), "de_dust2", A);
        history.Save();
        History.PlayerRecord a = history.Player(A)!;
        Assert.Equal((5060L, 760L, 5060L, 4), (a.Seconds, a.WeekSeconds, a.ServerSeconds["Main"], a.Sessions));
    }

    // A visit over midnight is cut at the panel's midnight, whether or not it was saved on the way
    [Fact]
    public void DaysAreCutAtThePanelsMidnight()
    {
        _zone = Zone("Test/+3", 3);
        _time = new FakeTime(new DateTimeOffset(2026, 1, 6, 20, 30, 0, TimeSpan.Zero));   // 23:30 there
        using History history = Start();
        Play(history, "Main", TimeSpan.FromHours(1), "de_dust2", A);
        Assert.Equal(new[] { (new DateOnly(2026, 1, 6), 1800L), (new DateOnly(2026, 1, 7), 1800L) }, history.DaysOf(A, new DateOnly(2026, 1, 1)).OrderBy(d => d.Key).Select(d => (d.Key, d.Value)));
    }
}
