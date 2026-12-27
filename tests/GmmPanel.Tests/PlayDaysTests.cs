using System.Text.Json;
using System.Text.RegularExpressions;
using GmmPanel.Data;
using GmmPanel.Pages;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// Play time by day and by map (History.Days.cs): a session cut at the panel's midnights, written as it ends or the map
// changes and read back with the running one added, the week's most played on a server, retention, an older panel.db
// brought up to date; and the server page's month: each day's peak, the bars drawn from them, and uptime from the samples
public sealed class PlayDaysTests : IDisposable
{
    private const string A = "76561197960265728", B = "76561197960265729", C = "76561197960265730";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;
    private readonly FakeTime _time = new();

    // GMT, and BST (+1) from the last Sunday in March 01:00 to the last Sunday in October 02:00 (local), as TimeZoneTests
    private static readonly TimeZoneInfo Uk = TimeZoneInfo.CreateCustomTimeZone("Test/UK-days", TimeSpan.Zero, "Test UK", "GMT", "BST", new[]
    {
        TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 5, DayOfWeek.Sunday))
    });

    public PlayDaysTests()
    {
        _store = new PanelStore(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), "{}");
    }

    public void Dispose() => TestFolder.Delete(_dir);

    private History Start() => new(_store, NullLogger<History>.Instance, null, _time, () => TimeZoneInfo.Utc);

    private DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    private static StatusSnapshot Status(string map, params string[] players) => new()
    {
        Players = players.Length, MaxPlayers = 10, Map = new NamedItem { Name = map, DisplayName = map + " label" },
        Roster = players.Select(id => new RosterEntry { SteamId = id, Name = "P" + id[^2..] }).ToList()
    };

    // Players as the old players.json had them (imported when History starts), so the boards have their records
    private void Players(params string[] ids)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "history"));
        File.WriteAllText(Path.Combine(_dir, "history", "players.json"),
            JsonSerializer.Serialize(ids.Select(id => new History.PlayerRecord { SteamId = id, Name = "P" + id[^2..], LastSeen = _time.GetUtcNow() }), Json));
    }

    private void Day(string steamId, DateOnly day, string server, long seconds) => _store.Db.Write((c, t) =>
        PanelDb.Execute(c, t, "INSERT INTO history_days (steamid, day, server, seconds) VALUES (@s, @d, @v, @n)", ("@s", steamId), ("@d", History.DayKey(day)), ("@v", server), ("@n", seconds)));

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) => new(2027, month, day, hour, minute, 0, TimeSpan.Zero);

    // ---------- Cut by day ----------

    [Fact]
    public void ASessionOverMidnightCountsOnBothDays()
    {
        // 23:00 to 01:30 UTC in winter (GMT): an hour on the 10th, an hour and a half on the 11th
        var days = History.ByDay(Utc(1, 10, 23), Utc(1, 11, 1, 30), Uk);
        Assert.Equal(new[] { (new DateOnly(2027, 1, 10), 3600L), (new DateOnly(2027, 1, 11), 5400L) }, days);
        // In summer the panel's midnight is 23:00 UTC: 22:30 to 23:30 UTC is half an hour each side
        Assert.Equal(new[] { (new DateOnly(2027, 7, 10), 1800L), (new DateOnly(2027, 7, 11), 1800L) }, History.ByDay(Utc(7, 10, 22, 30), Utc(7, 10, 23, 30), Uk));
        // Three days in one, whole seconds that add up to the stretch
        var long3 = History.ByDay(Utc(1, 10, 12).AddMilliseconds(400), Utc(1, 12, 12, 0).AddMilliseconds(100), Uk);
        Assert.Equal(3, long3.Count);
        Assert.Equal((long)(Utc(1, 12, 12) - Utc(1, 10, 12)).TotalSeconds - 1, long3.Sum(d => d.Seconds));
        Assert.Empty(History.ByDay(Utc(1, 10, 12), Utc(1, 10, 12), Uk));
        Assert.Empty(History.ByDay(Utc(1, 10, 12), Utc(1, 10, 11), Uk));
    }

    [Fact]
    public void AClockChangeDayIsItsRealLength()
    {
        // 31 October 2027: clocks go back, so the day has 25 hours
        var day = History.ByDay(Utc(10, 30, 23), Utc(11, 1, 0), Uk);   // From the 31st's midnight (BST) to the 1st's (GMT)
        Assert.Equal((new DateOnly(2027, 10, 31), 25 * 3600L), Assert.Single(day));
        Assert.Equal(new DateOnly(2027, 12, 24), History.DayOf(History.DayKey(new DateOnly(2027, 12, 24))));
        Assert.Equal(20271224, History.DayKey(new DateOnly(2027, 12, 24)));
    }

    // ---------- Counted as it's played, read with what isn't written yet ----------

    [Fact]
    public void ASessionEndingCountsItsDayAndItsMaps()
    {
        DateOnly today = Today;
        using (History history = Start())
        {
            history.OnStatus("Main", Status("de_dust2", A, B));
            _time.Advance(TimeSpan.FromMilliseconds(1100));
            history.OnStatus("Main", Status("de_mirage", A, B));   // dust2 ended: both played it
            _time.Advance(TimeSpan.FromMilliseconds(1100));
            history.OnStatus("Main", Status("de_mirage", B));      // A left

            long a = history.DaysOf(A, today).GetValueOrDefault(today);
            Assert.Equal(2, a);
            Assert.Equal(new[] { "de_dust2", "de_mirage" }, history.MapsOf(A, 5).Select(m => m.Map).Order());
            Assert.Equal("de_dust2 label", history.MapsOf(A, 5).Single(m => m.Map == "de_dust2").Label);
            // B is still on: their running session counts too
            Assert.Equal(2, history.DaysOf(B, today).GetValueOrDefault(today));
            Assert.Equal(2, history.MapsOf(B, 5).Count);
            Assert.Equal(new[] { A, B }, history.TopOn("main", today, 5, _ => false).Select(t => t.Player.SteamId).Order());
            Assert.Empty(history.TopOn("Other", today, 5, _ => false));
        }
        // The panel stopping ended B's session; all of it is there after a restart, and nothing counted twice
        using History again = Start();
        foreach (string id in new[] { A, B })
        {
            Assert.Equal(2, again.DaysOf(id, today).GetValueOrDefault(today));
            Assert.Equal(2, again.MapsOf(id, 5).Sum(m => m.Seconds));
            Assert.Equal(2, again.Player(id)!.Seconds);
        }
    }

    [Fact]
    public void AServerGoingOfflineEndsItsSessionsDays()
    {
        DateOnly today = Today;
        using History history = Start();
        history.OnStatus("Main", Status("de_dust2", A));
        _time.Advance(TimeSpan.FromMilliseconds(1100));
        history.OnOffline("Main");
        history.Save();
        long seconds = _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT SUM(seconds) FROM history_days WHERE steamid = @s", ("@s", A)));
        Assert.Equal(1, seconds);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, history.DaysOf(A, today).GetValueOrDefault(today));   // Not running any more: nothing added
    }

    // The week's most played on one server: its days only, from the day asked, most first, without those left off, and
    // only players the panel knows
    [Fact]
    public void TheMostPlayedOnAServerAddUpItsDays()
    {
        Players(A, B, C);
        using History history = Start();
        DateOnly today = Today, from = today.AddDays(-6);
        Day(A, today, "main", 100);
        Day(A, today.AddDays(-1), "main", 150);
        Day(A, today.AddDays(-10), "main", 9000);   // Before the week asked
        Day(B, today, "MAIN", 400);                  // Server names match in any case
        Day(B, today, "retake", 9000);               // Another server
        Day(C, today, "main", 50);
        Day("76561197960265799", today, "main", 9999);   // Not a player the panel knows

        var top = history.TopOn("Main", from, 5, _ => false);
        Assert.Equal(new[] { (B, 400L), (A, 250L), (C, 50L) }, top.Select(t => (t.Player.SteamId, t.Seconds)));
        Assert.Equal(new[] { A, C }, history.TopOn("main", from, 5, id => id == B).Select(t => t.Player.SteamId));
        Assert.Equal(B, Assert.Single(history.TopOn("main", from, 1, _ => false)).Player.SteamId);
        // A player's days, all servers together
        var days = history.DaysOf(B, from);
        Assert.Equal(9400, days[today]);
        Assert.Equal(new[] { today.AddDays(-10), today.AddDays(-1), today }, history.DaysOf(A, today.AddDays(-30)).Keys.Order());
    }

    // Days older than the players' retention go, and maps not played since; 0 keeps them
    [Fact]
    public void PruneKeepsDaysAsLongAsPlayers()
    {
        File.WriteAllText(Path.Combine(_dir, "panel.json"), """{"retention":{"playerDays":60}}""");
        DateOnly today = Today;
        using History history = Start();
        Day(A, today.AddDays(-59), "main", 10);
        Day(A, today.AddDays(-62), "main", 20);
        _store.Db.Write((c, t) =>
        {
            PanelDb.Execute(c, t, "INSERT INTO history_player_maps (steamid, map, label, seconds, last) VALUES (@s, 'de_old', '', 5, @at)", ("@s", A), ("@at", _time.GetUtcNow().AddDays(-61).ToUnixTimeMilliseconds()));
            PanelDb.Execute(c, t, "INSERT INTO history_player_maps (steamid, map, label, seconds, last) VALUES (@s, 'de_new', '', 5, @at)", ("@s", A), ("@at", _time.GetUtcNow().AddDays(-1).ToUnixTimeMilliseconds()));
        });
        history.Prune();
        Assert.Equal(10, history.DaysOf(A, today.AddDays(-100)).Values.Sum());
        Assert.Equal("de_new", Assert.Single(history.MapsOf(A, 5)).Map);
    }

    // panel.db from before (history at version 2): the new tables and columns are made and everything else stays
    [Fact]
    public void AnOlderDatabaseGetsTheTablesAndKeepsItsHistory()
    {
        using (History history = Start())
            history.OnStatus("main", Status("de_dust2", A));
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, "DROP TABLE history_days; DROP TABLE history_player_maps; "
            + "ALTER TABLE history_players DROP COLUMN last_server; ALTER TABLE history_players DROP COLUMN visit_start; ALTER TABLE history_maps DROP COLUMN seconds; ALTER TABLE history_maps DROP COLUMN last_on; UPDATE schema SET version = 2 WHERE store = 'history'"));

        using History again = Start();
        Assert.NotNull(again.Player(A));
        Assert.Single(again.RecentMaps("main", 5));
        Assert.Equal(6L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT version FROM schema WHERE store = 'history'")));
        Assert.Equal(2L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('history_days', 'history_player_maps')")));
    }

    // ---------- A server's month ----------

    [Fact]
    public void UptimeCountsSilencesLongerThanTheGap()
    {
        DateTimeOffset from = Utc(1, 10, 0), to = Utc(1, 11, 0);
        List<DateTimeOffset> Every5(DateTimeOffset start, DateTimeOffset end)
        {
            var list = new List<DateTimeOffset>();
            for (DateTimeOffset at = start; at <= end; at = at.AddMinutes(5).AddSeconds(15))   // A sample every 5 minutes and a bit, as they come
                list.Add(at);
            return list;
        }
        // Up all day, sampled from before the day began
        Assert.Equal(1.0, History.Uptime(Every5(from.AddMinutes(-9), to), from, to, sampledBefore: true));
        // Two hours silent: the first 10 minutes count as up (a restart), the rest as down
        var gap = Every5(from.AddMinutes(-9), to).Where(at => at <= from.AddHours(6) || at >= from.AddHours(8)).ToList();
        double silent = (gap.First(at => at >= from.AddHours(8)) - gap.Last(at => at <= from.AddHours(6))).TotalMinutes - 10;
        Assert.Equal(1 - silent / 1440, History.Uptime(gap, from, to, sampledBefore: true)!.Value, 6);
        // A server the panel first heard from at noon: its uptime counts from then
        Assert.Equal(1.0, History.Uptime(Every5(from.AddHours(12), to), from, to, sampledBefore: false));
        // Down since before the stretch: nothing at all is 0; never heard from, nothing to say
        Assert.Equal(0.0, History.Uptime(Array.Empty<DateTimeOffset>(), from, to, sampledBefore: true));
        Assert.Null(History.Uptime(Array.Empty<DateTimeOffset>(), from, to, sampledBefore: false));
        // Went quiet at 18:00 and still is
        Assert.Equal((18 * 60 + 10) / 1440.0, History.Uptime(Every5(from.AddMinutes(-9), from.AddHours(18)).Append(from.AddHours(18)).Distinct(), from, to, true)!.Value, 2);
    }

    [Fact]
    public void EachDaysPeakIsItsBusiestSampleOnThePanelsDay()
    {
        var samples = new List<(DateTimeOffset, int, int)>
        {
            (Utc(7, 1, 10), 3, 10), (Utc(7, 1, 12), 5, 10),
            (Utc(7, 1, 23, 30), 9, 10),   // 00:30 on the 2nd in BST
            (Utc(7, 3, 12), 0, 10),       // Up, nobody on
            (Utc(6, 30, 12), 8, 10)       // Before the first day
        };
        Assert.Equal(new int?[] { 5, 9, 0, null }, History.DailyPeaks(samples, new DateOnly(2027, 7, 1), 4, Uk));
    }

    [Fact]
    public void TheGridlinesAreRoundCountsThePeakFitsUnder()
    {
        // The step, twice over, reaches the peak: 10 players get lines at 5 and 10, 11 at 6 and 12, 64 at 40 and 80
        Assert.Equal(new[] { 1, 1, 1, 2, 2, 5, 6, 8, 20, 40, 60 }, new[] { 0, 1, 2, 3, 4, 10, 11, 16, 32, 64, 101 }.Select(Graph.Step));
    }

    [Fact]
    public void ThePlayersGraphShowsEachBucketsBusiestMoment()
    {
        // A day of samples, 5 minutes apart: 3 then 8 in the first 10 minutes, offline for an hour, then 4 alone
        DateTimeOffset from = new(2027, 1, 7, 0, 0, 0, TimeSpan.Zero), to = from.AddDays(1);
        var samples = new List<(DateTimeOffset At, int Players, int Max)> { (from, 3, 32), (from.AddMinutes(5), 8, 32), (from.AddMinutes(70), 4, 32) };
        string html = Graph.Players(samples, from, to, 600, 100, "graph", "Players").ToString()!;

        // 144 buckets of 10 minutes: the first is the busier sample, then empty ones (offline), the lone 4, and none after
        string points = Regex.Match(html, "data-points=\"([^\"]*)\"").Groups[1].Value;
        string[] buckets = points.Split(',');
        Assert.Equal(144, buckets.Length);
        Assert.Equal("8", buckets[0]);
        Assert.Equal("", buckets[1]);
        Assert.Equal("4", buckets[7]);
        Assert.Equal(2, buckets.Count(b => b.Length > 0));
        Assert.Contains("data-marks=\"hours\"", html);
        Assert.Contains("data-step=\"600000\"", html);

        // Two runs, so the line breaks once; the lone bucket still draws a step. Gridlines at 4 and 8, scaled so the upper
        // one is at 80% of the height
        Assert.Equal(2, Regex.Matches(Regex.Match(html, "class=\"line\" d=\"([^\"]*)\"").Groups[1].Value, "M").Count);
        Assert.Contains("d=\"M0,60H600M0,20H600\"", html);
        Assert.Contains("<span class=\"graph-y y1\" aria-hidden=\"true\">4</span><span class=\"graph-y y2\" aria-hidden=\"true\">8</span>", html);
        Assert.Contains("role=\"img\" aria-label=\"Players\"", html);
        Assert.DoesNotContain("style=", html);

        // A week is hours and a month 4 hours, marked by day and by week
        Assert.Contains("data-marks=\"days\"", Graph.Players(samples, from, from.AddDays(7), 600, 100, "graph", "Players").ToString());
        Assert.Contains("data-marks=\"weeks\"", Graph.Players(samples, from, from.AddDays(30), 600, 100, "graph", "Players").ToString());
    }

    [Fact]
    public void TheWeeksHaveASquareADay()
    {
        var today = new DateOnly(2027, 1, 6);   // A Wednesday
        Assert.Equal(new DateOnly(2026, 10, 19), Graph.FirstOfWeeks(today, 12));
        Assert.Equal(new DateOnly(2027, 1, 4), Graph.FirstOfWeeks(today, 1));
        var played = new Dictionary<DateOnly, long> { [today] = 5 * 3600, [today.AddDays(-1)] = 1800, [today.AddDays(-2)] = 30, [new DateOnly(2026, 10, 19)] = 7200 };
        string html = Graph.Weeks(played, today, 12).ToString()!;
        Assert.Equal(84, Regex.Matches(html, "<span").Count);
        Assert.Equal(4, Regex.Matches(html, "class=\"later\"").Count);   // Thursday to Sunday
        Assert.Single(Regex.Matches(html, "class=\"l4\""));
        Assert.Single(Regex.Matches(html, "class=\"l3\""));
        Assert.Single(Regex.Matches(html, "class=\"l1\""));
        Assert.Equal(84 - 4 - 3, Regex.Matches(html, "class=\"l0\"").Count);   // Under a minute counts as none
        Assert.StartsWith("<div class=\"act-grid\" aria-hidden=\"true\"><span class=\"l3\"", html);   // The first Monday at the top left
        Assert.Equal(new[] { 0, 1, 1, 2, 3, 4 }, new long[] { 59, 60, 3599, 3600, 7200, 14400 }.Select(Graph.Level));
    }

    // Site settings → Servers, Description: kept short, a line each paragraph, blank lines dropped
    [Fact]
    public void AServersDescriptionIsAFewShortLines()
    {
        Assert.Equal("One\nTwo", SiteModel.AboutText(" One \r\n\r\n Two \n"));
        Assert.Null(SiteModel.AboutProblem("One\nTwo"));
        Assert.NotNull(SiteModel.AboutProblem(new string('x', SiteModel.MaxAbout + 1)));
        Assert.NotNull(SiteModel.AboutProblem(string.Join('\n', Enumerable.Repeat("line", SiteModel.MaxAboutLines + 1))));
        Assert.Null(SiteModel.AboutProblem(string.Join('\n', Enumerable.Repeat("line", SiteModel.MaxAboutLines))));
        Assert.NotNull(SiteModel.AboutProblem("bell\u0007"));
    }
}
