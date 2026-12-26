using System.Globalization;
using GmmPanel.Agents;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// Seasons and the hall of fame. A season is a calendar month in the panel's time zone (PanelTime). As each ends, the panel
// keeps the top players (Site settings, Features: StatsSettings.Top) of two boards in panel.db: K4-System's Rank board (the
// site's ranks as they stand then: K4's points never reset) and the month's own play time (History: each player's total
// now, less their total when the month began). Stats' Hall of fame lists the seasons under the month being counted, as it
// would be kept if it ended now (Live), and a winner's public profile has a badge for each season they placed in.
// Features → Hall of fame switches it (on while Ranks & missions is, unless set).
//
// What's kept: the month being counted with everyone's play time at its start (seasons_now, seasons_start), and the
// winners (seasons_winners). JobClock's loop calls Tick every 15 seconds. A month that ended while the panel was off is
// recorded once, when it's back (nothing was counted meanwhile, so its play time is still right): its winners and the next
// month's start are written in one transaction, so a restart never records a month twice. When no server can read the
// ranks just then, only the Rank board waits, tried again every 5 minutes until the next month ends. While the feature is
// off nothing is counted; turned on again, counting starts from that moment.
public sealed class Seasons
{
    private const string Store = "seasons";
    public const string RankBoard = "ranks", PlayBoard = "played";

    private static readonly string[] Schema =
    {
        """
        CREATE TABLE seasons_now (id INTEGER PRIMARY KEY CHECK (id = 1), month TEXT NOT NULL, started INTEGER NOT NULL, ranks_due TEXT);
        CREATE TABLE seasons_start (steamid TEXT PRIMARY KEY, seconds INTEGER NOT NULL) WITHOUT ROWID;
        CREATE TABLE seasons_winners (month TEXT NOT NULL, board TEXT NOT NULL, place INTEGER NOT NULL, steamid TEXT NOT NULL, name TEXT NOT NULL,
            value INTEGER NOT NULL, rank TEXT NOT NULL, rank_no TEXT NOT NULL, PRIMARY KEY (month, board, steamid)) WITHOUT ROWID;
        CREATE INDEX seasons_winners_steamid ON seasons_winners (steamid);
        """
    };

    // One player placed in a season: Value is the points (Rank) or seconds (play time); Rank and RankNo name the rank then
    public sealed record Winner(string Month, string Board, int Place, string SteamId, string Name, long Value, string Rank = "", string RankNo = "");
    public sealed record Season(string Month, List<Winner> Ranks, List<Winner> Played);

    // The board's top as read now; Retry when no server could read it (try again), null rows with no retry when there are no
    // ranks to read (Ranks & missions off, or no server has K4-System)
    public sealed record RankRead(List<Winner>? Rows, bool Retry);

    private sealed record Now(string Month, DateTimeOffset Started, string? RanksDue);

    private static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(5);

    private readonly PanelStore _store;
    private readonly Func<List<(string SteamId, string Name, long Seconds)>> _totals;
    private readonly Func<int, CancellationToken, Task<RankRead>> _ranks;
    private readonly Func<string, bool> _hidden;
    private readonly Func<TimeZoneInfo> _zone;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _ticking = new(1, 1);
    private Now? _now;               // Under _ticking: what seasons_now holds, read once
    private bool _loaded;
    private DateTimeOffset _retryAt;
    private readonly TimeProvider _time;
    private long? _behindSince;      // When the clock was first seen in a month before the one counted

    // The clock shows an earlier month than the one being counted: it's wrong just now (a Raspberry Pi starting without the
    // network), or the panel's time zone was changed on the 1st. Nothing ends or begins; the month goes on once it's back. If it
    // stays that way this long, it was the month counted that was wrong, from a clock that had been ahead
    private static readonly TimeSpan BehindFor = TimeSpan.FromDays(2);

    public Seasons(PanelStore store, History history, Ranks ranks, UserPrefs prefs, ILogger<Seasons> logger)
        : this(store, () => history.Board(false, _ => false).Select(x => (x.Player.SteamId, x.Player.Name, x.Value)).ToList(),
            (top, _) => ReadRanksAsync(ranks, prefs, top), prefs.IsHidden, () => PanelTime.Zone, logger)
    {
    }

    // For tests: where the play time, the ranks and the hidden profiles come from, and the zone months are counted in
    internal Seasons(PanelStore store, Func<List<(string SteamId, string Name, long Seconds)>> totals, Func<int, CancellationToken, Task<RankRead>> ranks,
        Func<string, bool> hidden, Func<TimeZoneInfo> zone, ILogger logger, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _store = store;
        _totals = totals;
        _ranks = ranks;
        _hidden = hidden;
        _zone = zone;
        _logger = logger;
        store.Db.Ensure(Store, Schema);
    }

    public bool On => Features.On(_store.Current, "seasons");
    private int Top => _store.Current.Stats.Top;

    // "2026-12": the month a moment falls in, by the panel's clock
    public string MonthOf(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, _zone()).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // When the month being counted ends (the panel's midnight); null while nothing's counted
    public DateTimeOffset? Ends => Counting()?.Ends;

    // The month being counted, when it began and when it ends, as seasons_now holds them
    private (string Month, DateTimeOffset Starts, DateTimeOffset Ends)? Counting()
    {
        string? month = Read(c => PanelDb.Scalar<string?>(c, null, "SELECT month FROM seasons_now WHERE id = 1"));
        if (month == null || !DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime first))
            return null;
        return (month, PanelTime.FromLocal(first, _zone()), PanelTime.FromLocal(first.AddMonths(1), _zone()));
    }

    // The month that ended whose Rank board no server could read yet (it's tried again), else null
    public string? RanksDue => Read(c => PanelDb.Scalar<string?>(c, null, "SELECT ranks_due FROM seasons_now WHERE id = 1"));

    // ---------- The clock ----------

    // Never throws: a busy database or a slow server waits for the next tick
    public async Task TickAsync(DateTimeOffset now, CancellationToken stop = default)
    {
        if (!await _ticking.WaitAsync(0, stop))
            return;   // The last tick still reads the ranks
        try
        {
            if (!_loaded)
            {
                _now = Load();
                _loaded = true;
            }
            if (!On)
            {
                if (_now != null)
                    Forget();
                return;
            }
            string month = MonthOf(now);
            if (_now == null)
            {
                Begin(month, now, null, ranksDue: null);
                return;
            }
            if (string.CompareOrdinal(month, _now.Month) < 0)
            {
                _behindSince ??= _time.GetTimestamp();
                if (_time.GetElapsedTime(_behindSince.Value) >= BehindFor)
                    CountAs(month, now);
                return;
            }
            _behindSince = null;
            if (_now.Month == month)
            {
                if (_now.RanksDue is { } due && (now >= _retryAt || now < _retryAt - RetryEvery))   // Or the clock went back
                    await RetryRanksAsync(due, now, stop);
                return;
            }
            // The month counted has ended: its winners, then the month now, in one go
            RankRead ranks = await _ranks(Top, stop);
            Begin(month, now, (_now, Played(), ranks.Rows), ranks.Rows == null && ranks.Retry ? _now.Month : null);
            if (ranks.Rows == null && ranks.Retry)
                _retryAt = now + RetryEvery;
            _logger.LogInformation("Hall of fame: {Month} recorded{Wait}", _now.Month, ranks.Rows == null && ranks.Retry ? ", its Rank board once a server can read it" : "");
        }
        catch (Exception error) when (error is not OperationCanceledException || !stop.IsCancellationRequested)
        {
            _logger.LogWarning("Hall of fame: the season couldn't be checked ({Error}); it's tried again shortly", error.Message);
        }
        finally
        {
            _ticking.Release();
        }
    }

    // The month just counted, its top play times
    private List<Winner> Played() => Placed(MonthPlay(), _now!.Month, PlayBoard, Top);

    // The month's play time so far, most first: each player's total now less their total at its start, a minute at least,
    // hidden profiles left out
    private List<(string SteamId, string Name, long Seconds)> MonthPlay()
    {
        Dictionary<string, long> start = Read(c =>
        {
            using SqliteCommand command = PanelDb.Command(c, null, "SELECT steamid, seconds FROM seasons_start");
            using SqliteDataReader row = command.ExecuteReader();
            var found = new Dictionary<string, long>();
            while (row.Read())
                found[row.GetString(0)] = row.GetInt64(1);
            return found;
        });
        return _totals().Select(p => (p.SteamId, p.Name, Seconds: p.Seconds - start.GetValueOrDefault(p.SteamId)))
            .Where(p => p.Seconds >= 60 && !_hidden(p.SteamId)).OrderByDescending(p => p.Seconds).ThenBy(p => p.SteamId, StringComparer.Ordinal).ToList();
    }

    // Places on a board, as Stats counts them: one more than everyone above, so ties share one; those placed within the top
    internal static List<Winner> Placed(IEnumerable<(string SteamId, string Name, long Value)> best, string month, string board, int top)
    {
        var placed = new List<Winner>();
        long? last = null;
        int place = 0, seen = 0;
        foreach (var (steamId, name, value) in best)
        {
            seen++;
            if (value != last)
                place = seen;
            last = value;
            if (place > top)
                break;
            placed.Add(new Winner(month, board, place, steamId, name, value));
        }
        return placed;
    }

    // The ranks for a month that ended when no server could read them
    private async Task RetryRanksAsync(string due, DateTimeOffset now, CancellationToken stop)
    {
        _retryAt = now + RetryEvery;
        RankRead ranks = await _ranks(Top, stop);
        if (ranks.Rows == null && ranks.Retry)
            return;
        _store.Db.Write((c, t) =>
        {
            if (ranks.Rows != null)
                Add(c, t, ranks.Rows.Select(w => w with { Month = due }));
            PanelDb.Execute(c, t, "UPDATE seasons_now SET ranks_due = NULL WHERE id = 1");
        });
        _now = _now! with { RanksDue = null };
        if (ranks.Rows != null)
            _logger.LogInformation("Hall of fame: {Month}'s Rank board recorded", due);
    }

    // A month begins: everyone's play time now is its start. With the month that ended (its winners), in the same transaction
    private void Begin(string month, DateTimeOffset at, (Now Ended, List<Winner> Played, List<Winner>? Ranks)? ended, string? ranksDue)
    {
        var totals = _totals();
        _store.Db.Write((c, t) =>
        {
            if (ended is { } last)
            {
                Add(c, t, last.Played);
                if (last.Ranks != null)
                    Add(c, t, last.Ranks.Select(w => w with { Month = last.Ended.Month }));
            }
            PanelDb.Execute(c, t, "DELETE FROM seasons_start");
            using (SqliteCommand add = PanelDb.Command(c, t, "INSERT OR REPLACE INTO seasons_start (steamid, seconds) VALUES (@steamid, @seconds)", ("@steamid", ""), ("@seconds", 0L)))
                foreach (var (steamId, _, seconds) in totals.Where(p => p.Seconds > 0))
                {
                    add.Parameters["@steamid"].Value = steamId;
                    add.Parameters["@seconds"].Value = seconds;
                    add.ExecuteNonQuery();
                }
            PanelDb.Execute(c, t, "INSERT INTO seasons_now (id, month, started, ranks_due) VALUES (1, @month, @started, @due) " +
                "ON CONFLICT (id) DO UPDATE SET month = @month, started = @started, ranks_due = @due",
                ("@month", month), ("@started", at.ToUnixTimeMilliseconds()), ("@due", ranksDue));
        });
        _now = new Now(month, at, ranksDue);
    }

    // The same count under the month the clock says it is
    private void CountAs(string month, DateTimeOffset at)
    {
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, "UPDATE seasons_now SET month = @month, started = @started WHERE id = 1", ("@month", month), ("@started", at.ToUnixTimeMilliseconds())));
        _logger.LogWarning("Hall of fame: {Was} was being counted, but the clock has said {Month} for days: it's counted as that", _now!.Month, month);
        _now = _now with { Month = month, Started = at };
        _behindSince = null;
    }

    // Players the panel no longer knows (Retention): should one come back, their play time starts from nothing, so their
    // month does too, and isn't less what they had before
    public void Prune() => _store.Db.Write((c, t) => PanelDb.Execute(c, t, "DELETE FROM seasons_start WHERE steamid NOT IN (SELECT steamid FROM history_players)"));

    // Switched off: the month being counted goes (the winners stay)
    private void Forget()
    {
        _store.Db.Write((c, t) =>
        {
            PanelDb.Execute(c, t, "DELETE FROM seasons_now");
            PanelDb.Execute(c, t, "DELETE FROM seasons_start");
        });
        _now = null;
    }

    // A season's winners go in once: a month already there keeps what it has
    private static void Add(SqliteConnection c, SqliteTransaction t, IEnumerable<Winner> winners)
    {
        using SqliteCommand add = PanelDb.Command(c, t, "INSERT OR IGNORE INTO seasons_winners (month, board, place, steamid, name, value, rank, rank_no) " +
            "VALUES (@month, @board, @place, @steamid, @name, @value, @rank, @rankNo)",
            ("@month", ""), ("@board", ""), ("@place", 0), ("@steamid", ""), ("@name", ""), ("@value", 0L), ("@rank", ""), ("@rankNo", ""));
        foreach (Winner w in winners)
        {
            add.Parameters["@month"].Value = w.Month;
            add.Parameters["@board"].Value = w.Board;
            add.Parameters["@place"].Value = w.Place;
            add.Parameters["@steamid"].Value = w.SteamId;
            add.Parameters["@name"].Value = w.Name;
            add.Parameters["@value"].Value = w.Value;
            add.Parameters["@rank"].Value = w.Rank;
            add.Parameters["@rankNo"].Value = w.RankNo;
            add.ExecuteNonQuery();
        }
    }

    private Now? Load() => Read(c =>
    {
        using SqliteCommand command = PanelDb.Command(c, null, "SELECT month, started, ranks_due FROM seasons_now WHERE id = 1");
        using SqliteDataReader row = command.ExecuteReader();
        return row.Read() ? new Now(row.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(1)), row.IsDBNull(2) ? null : row.GetString(2)) : null;
    });

    private T Read<T>(Func<SqliteConnection, T> read) => _store.Db.Read(read);

    // K4-System's Rank board, the site's: its first page, the top places only, without hidden profiles (their places stay K4's).
    // While Ranks & missions is on and no server can read it (servers still connecting after a restart), it's tried again
    private static async Task<RankRead> ReadRanksAsync(Ranks ranks, UserPrefs prefs, int top)
    {
        if (!ranks.On)
            return new RankRead(null, false);
        if (!ranks.Ready)
            return new RankRead(null, true);
        CommandResult result = await ranks.BoardAsync("ranks", "", 1);
        if (!result.Ok || result.Data is not { } data)
            return new RankRead(null, true);
        static long Number(string? text) => long.TryParse(text, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out long n) ? n : 0;
        return new RankRead(data.Rows.Where(r => History.IsSteamId(r.GetValueOrDefault("steamid") ?? "") && !prefs.IsHidden(r["steamid"]!))
            .Select(r => new Winner("", RankBoard, (int)Number(r.GetValueOrDefault("place")), r["steamid"]!, r.GetValueOrDefault("name") ?? "", Number(r.GetValueOrDefault("points")),
                r.GetValueOrDefault("rank") ?? "", r.GetValueOrDefault("rank.no") ?? ""))
            .Where(w => w.Place is >= 1 && w.Place <= top).ToList(), false);
    }

    // ---------- For the pages ----------

    // Past seasons, newest first, a page of them; how many there are. Players who hide their profile now are left out
    public (List<Season> Seasons, int Total) Past(int page, int pageSize) => Read(c =>
    {
        int total = (int)PanelDb.Scalar<long>(c, null, "SELECT COUNT(DISTINCT month) FROM seasons_winners");
        var months = new List<string>();
        using (SqliteCommand command = PanelDb.Command(c, null, "SELECT DISTINCT month FROM seasons_winners ORDER BY month DESC LIMIT @limit OFFSET @offset",
            ("@limit", pageSize), ("@offset", (Math.Max(page, 1) - 1) * pageSize)))
        using (SqliteDataReader row = command.ExecuteReader())
            while (row.Read())
                months.Add(row.GetString(0));
        var winners = new List<Winner>();
        if (months.Count > 0)
        {
            using SqliteCommand command = PanelDb.Command(c, null, "SELECT month, board, place, steamid, name, value, rank, rank_no FROM seasons_winners " +
                "WHERE month >= @first AND month <= @last ORDER BY month DESC, board, place, value DESC, name", ("@first", months[^1]), ("@last", months[0]));
            using SqliteDataReader row = command.ExecuteReader();
            while (row.Read())
                winners.Add(new Winner(row.GetString(0), row.GetString(1), row.GetInt32(2), row.GetString(3), row.GetString(4), row.GetInt64(5), row.GetString(6), row.GetString(7)));
        }
        var shown = winners.Where(w => !_hidden(w.SteamId)).ToList();
        return (months.Select(m => new Season(m, shown.Where(w => w.Month == m && w.Board == RankBoard).ToList(), shown.Where(w => w.Month == m && w.Board == PlayBoard).ToList())).ToList(), total);
    });

    // The month being counted, as it would be kept if it ended now (Stats' hall of fame shows it above the past ones): the
    // top 3 of each board, the Rank board as it stands and the month's play time so far, and a player's own play-time place.
    // RanksWait: no server can read the ranks just now. Null while nothing's counted, and between the month's end and the
    // tick that keeps it
    public sealed record Live(string Month, DateTimeOffset Starts, DateTimeOffset Ends, List<Winner> Ranks, bool RanksWait, List<Winner> Played, Winner? Mine);
    public const int LiveTop = 3;

    public async Task<Live?> LiveAsync(DateTimeOffset now, string? viewer = null, Task? limit = null, CancellationToken stop = default)
    {
        if (!On || Counting() is not { } counting || now >= counting.Ends)
            return null;
        RankRead ranks = (limit == null ? await _ranks(LiveTop, stop) : await _ranks(LiveTop, stop).Within(limit)) ?? new RankRead(null, true);
        List<Winner> played = PlayedSoFar(counting.Month, now);
        return new Live(counting.Month, counting.Starts, counting.Ends, ranks.Rows?.Select(w => w with { Month = counting.Month }).ToList() ?? new(), ranks.Rows == null && ranks.Retry,
            played.TakeWhile(w => w.Place <= LiveTop).ToList(), viewer == null ? null : played.FirstOrDefault(w => w.SteamId == viewer));
    }

    // The month's play time so far, everyone placed: worked out at most once a minute and shared, as Stats' boards are
    private static readonly TimeSpan LiveEvery = TimeSpan.FromMinutes(1);
    private readonly object _liveLock = new();
    private (DateTimeOffset At, string Month, List<Winner> Placed)? _live;

    private List<Winner> PlayedSoFar(string month, DateTimeOffset now)
    {
        lock (_liveLock)
        {
            if (_live is { } known && known.Month == month && now >= known.At && now - known.At < LiveEvery)
                return known.Placed;
            List<Winner> placed = Placed(MonthPlay(), month, PlayBoard, int.MaxValue);
            _live = (now, month, placed);
            return placed;
        }
    }

    // A player's seasons, newest first: their best place in each, and on which boards they placed
    public List<(string Month, int Place, List<Winner> Boards)> Of(string steamId) => Read(c =>
    {
        using SqliteCommand command = PanelDb.Command(c, null, "SELECT month, board, place, steamid, name, value, rank, rank_no FROM seasons_winners WHERE steamid = @steamid ORDER BY month DESC, place",
            ("@steamid", steamId));
        using SqliteDataReader row = command.ExecuteReader();
        var winners = new List<Winner>();
        while (row.Read())
            winners.Add(new Winner(row.GetString(0), row.GetString(1), row.GetInt32(2), row.GetString(3), row.GetString(4), row.GetInt64(5), row.GetString(6), row.GetString(7)));
        return winners.GroupBy(w => w.Month).Select(g => (g.Key, g.Min(w => w.Place), g.OrderBy(w => w.Place).ToList())).ToList();
    });

    // "December 2026" in the reader's language
    public static string Title(string month)
    {
        if (!DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime first))
            return month;
        string year = first.Year.ToString(CultureInfo.InvariantCulture);
        return first.Month switch
        {
            1 => Lang.F("January {0}", year), 2 => Lang.F("February {0}", year), 3 => Lang.F("March {0}", year), 4 => Lang.F("April {0}", year),
            5 => Lang.F("May {0}", year), 6 => Lang.F("June {0}", year), 7 => Lang.F("July {0}", year), 8 => Lang.F("August {0}", year),
            9 => Lang.F("September {0}", year), 10 => Lang.F("October {0}", year), 11 => Lang.F("November {0}", year), _ => Lang.F("December {0}", year)
        };
    }
}
