using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// Play time by day and by map, for a server's page (the week's most played) and the public profiles (their last 12 weeks,
// their top maps). history_days holds each player's seconds on each server each day, the day as the panel's clock has it
// (PanelTime: a session over midnight counts on both days); history_player_maps their seconds on each map. Both fill as a
// visit's time is counted (History.Visits.cs): it waits in _played and goes into the tables with the players' own totals at
// the next save, so the three always agree. What's waiting, and what's played since it was last counted, are added as they're
// read. Kept as long as players are (Retention, PlayerDays).
public sealed partial class History
{
    private const string DaysSchema = """
        CREATE TABLE history_days (steamid TEXT NOT NULL, day INTEGER NOT NULL, server TEXT NOT NULL COLLATE NOCASE, seconds INTEGER NOT NULL,
            PRIMARY KEY (steamid, day, server)) WITHOUT ROWID;
        CREATE INDEX history_days_server ON history_days (server, day);
        CREATE INDEX history_days_day ON history_days (day);
        CREATE TABLE history_player_maps (steamid TEXT NOT NULL, map TEXT NOT NULL COLLATE NOCASE, label TEXT NOT NULL,
            seconds INTEGER NOT NULL, last INTEGER NOT NULL, PRIMARY KEY (steamid, map)) WITHOUT ROWID;
        CREATE INDEX history_player_maps_last ON history_player_maps (last);
        """;

    private const string AddDaySql = "INSERT INTO history_days (steamid, day, server, seconds) VALUES (@steamid, @day, @server, @seconds) "
        + "ON CONFLICT (steamid, day, server) DO UPDATE SET seconds = seconds + excluded.seconds";
    private const string AddPlayerMapSql = "INSERT INTO history_player_maps (steamid, map, label, seconds, last) VALUES (@steamid, @map, @label, @seconds, @last) "
        + "ON CONFLICT (steamid, map) DO UPDATE SET seconds = seconds + excluded.seconds, last = max(last, excluded.last), "
        + "label = CASE WHEN excluded.label = '' THEN label ELSE excluded.label END";

    // Time counted and not in the tables yet: seconds by player, day and server, and by player and map
    private sealed class Waiting
    {
        public Dictionary<(string SteamId, int Day, string Server), long> Days { get; } = new();
        public Dictionary<(string SteamId, string Map), (string Label, long Seconds, DateTimeOffset Last)> Maps { get; } = new();
        public bool Empty => Days.Count == 0 && Maps.Count == 0;

        public void Add((string SteamId, int Day, string Server) day, long seconds) => Days[day] = Days.GetValueOrDefault(day) + seconds;

        // label: the name the server gave the map last ("" when it gave none: the one before stays)
        public void Add((string SteamId, string Map) map, string label, long seconds, DateTimeOffset last)
        {
            var was = Maps.GetValueOrDefault(map);
            Maps[map] = (label.Length > 0 ? label : was.Label ?? "", was.Seconds + seconds, last > was.Last ? last : was.Last);
        }

        // Another's, from before this one's
        public void Add(Waiting before)
        {
            foreach (var (day, seconds) in before.Days)
                Add(day, seconds);
            foreach (var (map, (label, seconds, last)) in before.Maps)
                Add(map, Maps.TryGetValue(map, out var newer) && newer.Label.Length > 0 ? newer.Label : label, seconds, last);
        }
    }

    private Waiting _played = new();   // Under _lock

    private static void WritePlayed(SqliteConnection c, SqliteTransaction t, Waiting played)
    {
        using (SqliteCommand add = Statement(c, t, AddDaySql))
            foreach (var ((steamId, day, server), seconds) in played.Days)
                Run(add, steamId, day, server, seconds);
        using (SqliteCommand add = Statement(c, t, AddPlayerMapSql))
            foreach (var ((steamId, map), (label, seconds, last)) in played.Maps)
                Run(add, steamId, map, label, seconds, last.ToUnixTimeMilliseconds());
    }

    // What the tables say and what's not in them yet, as one: a save moves time from the one to the other, so none may run
    // between the two reads
    private T Together<T>(Func<SqliteConnection, T> tables, Action<T> rest)
    {
        _save.EnterReadLock();
        try
        {
            T found = _store.Db.Read(tables);
            lock (_lock)
                rest(found);
            return found;
        }
        finally
        {
            _save.ExitReadLock();
        }
    }

    // Play time older than the players' retention: the days before it, and maps not played since
    private void PruneDays(DateTimeOffset cut)
    {
        _store.Db.DeleteInChunks("history_days", "steamid, day, server", "day < @cut", ("@cut", DayKey(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(cut, _zone()).DateTime))));
        _store.Db.DeleteInChunks("history_player_maps", "steamid, map", "last < @cut", ("@cut", cut.ToUnixTimeMilliseconds()));
    }

    // A day as the tables keep it, 20261224, and back
    internal static int DayKey(DateOnly day) => day.Year * 10000 + day.Month * 100 + day.Day;
    internal static DateOnly DayOf(int key) => new(key / 10000, key / 100 % 100, key % 100);

    // A stretch cut at each midnight of a time zone: the whole seconds on each day, adding up to the stretch's own. A clock
    // change makes that day 23 or 25 hours long
    internal static List<(DateOnly Day, long Seconds)> ByDay(DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone)
    {
        var days = new List<(DateOnly, long)>();
        long total = (long)Math.Max(0, (to - from).TotalSeconds), counted = 0;
        DateTimeOffset at = from;
        while (counted < total)
        {
            DateOnly day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
            DateTimeOffset next = PanelTime.FromLocal(day.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
            if (next <= at)
                next = at.AddDays(1);   // Never stands still
            long upTo = next >= to ? total : Math.Min(total, (long)(next - from).TotalSeconds);
            if (upTo > counted)
                days.Add((day, upTo - counted));
            counted = Math.Max(counted, upTo);
            at = next;
        }
        return days;
    }

    // ---------- For the pages ----------

    // A player's play time each day from a day on (the panel's days), all servers together
    public Dictionary<DateOnly, long> DaysOf(string steamId, DateOnly from)
    {
        Moment now = Now();
        return Together(c =>
        {
            using SqliteCommand command = PanelDb.Command(c, null, "SELECT day, SUM(seconds) FROM history_days WHERE steamid = @steamid AND day >= @from GROUP BY day",
                ("@steamid", steamId), ("@from", DayKey(from)));
            using SqliteDataReader row = command.ExecuteReader();
            var days = new Dictionary<DateOnly, long>();
            while (row.Read())
                days[DayOf(row.GetInt32(0))] = row.GetInt64(1);
            return days;
        }, days =>
        {
            foreach (var (key, seconds) in _played.Days)
                if (key.SteamId == steamId && key.Day >= DayKey(from))
                    days[DayOf(key.Day)] = days.GetValueOrDefault(DayOf(key.Day)) + seconds;
            if (RestOf(steamId, now) is { } rest)
                foreach (var (day, seconds) in ByDay(rest.From, rest.To, now.Zone))
                    if (day >= from)
                        days[day] = days.GetValueOrDefault(day) + seconds;
        });
    }

    // The most played on a server from a day on (the panel's days): copies of their records, most first, without those left off
    public List<(PlayerRecord Player, long Seconds)> TopOn(string server, DateOnly from, int count, Func<string, bool> leftOff)
    {
        Moment now = Now();
        var totals = Together(c =>
        {
            using SqliteCommand command = PanelDb.Command(c, null, "SELECT steamid, SUM(seconds) FROM history_days WHERE server = @server AND day >= @from GROUP BY steamid",
                ("@server", server), ("@from", DayKey(from)));
            using SqliteDataReader row = command.ExecuteReader();
            var found = new Dictionary<string, long>();
            while (row.Read())
                found[row.GetString(0)] = row.GetInt64(1);
            return found;
        }, found =>
        {
            bool Here(string on) => on.Equals(server, StringComparison.OrdinalIgnoreCase);
            foreach (var (key, seconds) in _played.Days)
                if (Here(key.Server) && key.Day >= DayKey(from))
                    found[key.SteamId] = found.GetValueOrDefault(key.SteamId) + seconds;
            foreach (string steamId in _online.GetValueOrDefault(server)?.Keys.ToList() ?? new())
                if (RestOf(steamId, now) is { } rest && Here(rest.Server))
                    foreach (var (day, seconds) in ByDay(rest.From, rest.To, now.Zone))
                        if (day >= from)
                            found[steamId] = found.GetValueOrDefault(steamId) + seconds;
        });
        var top = totals.Where(t => t.Value > 0 && !leftOff(t.Key)).OrderByDescending(t => t.Value).ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
        var rows = new List<(PlayerRecord, long)>();
        lock (_lock)
            foreach (var (steamId, seconds) in top)
            {
                if (rows.Count == count)
                    break;
                if (_players.TryGetValue(steamId, out PlayerRecord? record))
                    rows.Add((Copy(record), seconds));
            }
        return rows;
    }

    // A player's most played maps, with the name the server last gave each
    public sealed record PlayerMap(string Map, string Label, long Seconds);

    public List<PlayerMap> MapsOf(string steamId, int count)
    {
        Moment now = Now();
        var maps = Together(c =>
        {
            using SqliteCommand command = PanelDb.Command(c, null, "SELECT map, label, seconds FROM history_player_maps WHERE steamid = @steamid", ("@steamid", steamId));
            using SqliteDataReader row = command.ExecuteReader();
            var found = new Dictionary<string, PlayerMap>(StringComparer.OrdinalIgnoreCase);
            while (row.Read())
                found[row.GetString(0)] = new PlayerMap(row.GetString(0), row.GetString(1), row.GetInt64(2));
            return found;
        }, found =>
        {
            void Add(string map, string label, long seconds)
            {
                PlayerMap was = found.GetValueOrDefault(map) ?? new PlayerMap(map, "", 0);
                found[map] = was with { Label = label.Length > 0 ? label : was.Label, Seconds = was.Seconds + seconds };
            }
            foreach (var (key, (label, seconds, _)) in _played.Maps)
                if (key.SteamId == steamId)
                    Add(key.Map, label, seconds);
            if (RestOf(steamId, now) is { } rest && _mapNow.TryGetValue(rest.Server, out Playing? map))
                Add(map.Map, map.Label, rest.Seconds);
        });
        return maps.Values.Where(m => m.Seconds > 0).OrderByDescending(m => m.Seconds).ThenBy(m => m.Map, StringComparer.OrdinalIgnoreCase).Take(count).ToList();
    }

    // ---------- A server's month: how busy each day, and how much of it the server was up ----------

    // A sample counts as up until the next one when that comes within this (a status comes every 30 s, a sample every 5
    // minutes), so a restart or the panel's own update doesn't count as down; a longer silence does, past its first minutes
    public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(10);

    // Whether the panel heard from a server before a time (an older sample is kept): its uptime counts from there
    public bool SampledBefore(string server, DateTimeOffset at) => _store.Db.Read(c =>
        PanelDb.Scalar<long>(c, null, "SELECT EXISTS (SELECT 1 FROM history_counts WHERE server = @server AND at < @at)", ("@server", server), ("@at", at.ToUnixTimeMilliseconds())) != 0);

    // How much of a stretch the server was up, 0 to 1, from its samples' times (give those from MaxGap before it): each
    // sample counts until the next, or MaxGap at most. The stretch starts at the first sample when there was none before it.
    // The panel's own time off counts as the server's, as nothing was heard. Null when there's nothing to go on
    public static double? Uptime(IEnumerable<DateTimeOffset> samples, DateTimeOffset from, DateTimeOffset to, bool sampledBefore)
    {
        var at = samples.Where(s => s <= to).Order().ToList();
        if (at.Count == 0)
            return sampledBefore && to > from ? 0 : null;
        DateTimeOffset start = sampledBefore || at[0] < from ? from : at[0];
        double whole = (to - start).TotalSeconds;
        if (whole <= 0)
            return null;
        double up = 0;
        for (int i = 0; i < at.Count; i++)
        {
            DateTimeOffset next = i + 1 < at.Count ? at[i + 1] : to;
            DateTimeOffset begin = at[i] > start ? at[i] : start, end = next < at[i] + MaxGap ? next : at[i] + MaxGap;
            if (end > to)
                end = to;
            if (end > begin)
                up += (end - begin).TotalSeconds;
        }
        return Math.Clamp(up / whole, 0, 1);
    }

    // A server's busiest moment on each of a run of days (the panel's days), oldest first: null on a day it sent nothing
    public static int?[] DailyPeaks(IEnumerable<(DateTimeOffset At, int Players, int Max)> samples, DateOnly first, int days, TimeZoneInfo zone)
    {
        var peaks = new int?[days];
        foreach (var sample in samples)
        {
            int i = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(sample.At, zone).DateTime).DayNumber - first.DayNumber;
            if (i >= 0 && i < days)
                peaks[i] = Math.Max(peaks[i] ?? 0, sample.Players);
        }
        return peaks;
    }
}
