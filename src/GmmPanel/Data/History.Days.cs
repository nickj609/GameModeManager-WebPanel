using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// Play time by day and by map, for a server's page (the week's most played) and the public profiles (their last 12 weeks,
// their top maps). history_days holds each player's seconds on each server each day, the day as the panel's clock has it
// (PanelTime: a session over midnight counts on both days); history_player_maps their seconds on each map. Both fill as time
// is played out: a player leaving, a server going offline, the panel stopping, and a server changing map (its players' time
// on the map that ended). What's played is noted under the lock and written once it's let go; what can't be written then is
// tried again with the next save. The sessions running now are added as they're read. Kept as long as players are
// (Retention, PlayerDays).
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

    // A stretch played on one server, on one map ("" when the server didn't say which)
    private readonly record struct Stretch(string SteamId, string Server, string Map, string Label, DateTimeOffset From, DateTimeOffset To);

    private const int MaxWaiting = 100_000;   // Stretches kept while the database can't take them; the oldest go past this
    private List<Stretch> _played = new();     // Under _lock: noted, not written yet
    // Under _lock: how far each session running now has been noted (its server's last map change), so no time counts twice
    private readonly Dictionary<string, Dictionary<string, DateTimeOffset>> _noted = new(StringComparer.OrdinalIgnoreCase);

    // Under _lock: a server's map changed, or it named one for the first time: who's on played the one before until now
    private void MapStarted(string server, MapPlay? before, DateTimeOffset now)
    {
        if (!_mapNow.TryGetValue(server, out MapPlay? current) || (before != null && current.Start == before.Start) || !_online.TryGetValue(server, out var online))
            return;
        foreach (var (steamId, since) in online)
            Note(server, steamId, since, now, before);
    }

    // Under _lock: a session ending, its time since it was last noted on the map playing now
    private void Played(string server, string steamId, DateTimeOffset since, DateTimeOffset now)
    {
        Note(server, steamId, since, now, _mapNow.GetValueOrDefault(server));
        _noted.GetValueOrDefault(server)?.Remove(steamId);
    }

    private void Note(string server, string steamId, DateTimeOffset since, DateTimeOffset now, MapPlay? map)
    {
        if (!_noted.TryGetValue(server, out var noted))
            _noted[server] = noted = new();
        DateTimeOffset from = noted.TryGetValue(steamId, out DateTimeOffset last) && last > since ? last : since;
        noted[steamId] = now;
        if (now > from)
            _played.Add(new Stretch(steamId, server, map?.Map ?? "", map?.Label ?? "", from, now));
        if (_played.Count > MaxWaiting)
            _played.RemoveRange(0, _played.Count - MaxWaiting);
    }

    // Under _lock: what's played and not in the tables yet: the stretches waiting, and each session running now since it was
    // last noted, on the map playing now
    private List<Stretch> Unwritten(DateTimeOffset now, Func<string, string, bool> which)
    {
        var list = _played.Where(s => which(s.Server, s.SteamId)).ToList();
        foreach (var (server, online) in _online)
            foreach (var (steamId, since) in online)
                if (which(server, steamId))
                {
                    DateTimeOffset from = _noted.GetValueOrDefault(server)?.GetValueOrDefault(steamId) is { } last && last > since ? last : since;
                    MapPlay? map = _mapNow.GetValueOrDefault(server);
                    if (now > from)
                        list.Add(new Stretch(steamId, server, map?.Map ?? "", map?.Label ?? "", from, now));
                }
        return list;
    }

    // What's been played since the last write, into the tables: by day in the panel's time zone and by map, in one
    // transaction. When the database can't take it now, it waits for the next save
    private void WriteDays()
    {
        List<Stretch> played;
        lock (_lock)
        {
            if (_played.Count == 0)
                return;
            played = _played;
            _played = new();
        }
        TimeZoneInfo zone = PanelTime.Zone;
        // Server and map names match in any case, as in the tables
        var days = new Dictionary<(string SteamId, int Day, string Key), (string Server, long Seconds)>();
        var maps = new Dictionary<(string SteamId, string Key), (string Map, string Label, long Seconds, long Last)>();
        foreach (Stretch s in played)
        {
            foreach (var (day, seconds) in ByDay(s.From, s.To, zone))
            {
                var on = (s.SteamId, DayKey(day), s.Server.ToLowerInvariant());
                days[on] = (s.Server, days.GetValueOrDefault(on).Seconds + seconds);
            }
            long length = (long)(s.To - s.From).TotalSeconds;
            if (s.Map.Length == 0 || length <= 0)
                continue;
            var key = (s.SteamId, s.Map.ToLowerInvariant());
            var was = maps.GetValueOrDefault(key);
            maps[key] = (s.Map, s.Label.Length > 0 ? s.Label : was.Label ?? "", was.Seconds + length, Math.Max(was.Last, s.To.ToUnixTimeMilliseconds()));
        }
        try
        {
            _store.Db.Write((c, t) =>
            {
                using (SqliteCommand add = Statement(c, t, AddDaySql))
                    foreach (var ((steamId, day, _), (server, seconds)) in days)
                        Run(add, steamId, day, server, seconds);
                using (SqliteCommand add = Statement(c, t, AddPlayerMapSql))
                    foreach (var ((steamId, _), (map, label, seconds, last)) in maps)
                        Run(add, steamId, map, label, seconds, last);
            });
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            lock (_lock)
            {
                _played.InsertRange(0, played);
                if (_played.Count > MaxWaiting)
                    _played.RemoveRange(0, _played.Count - MaxWaiting);
            }
            _logger.LogWarning("History: play time by day couldn't be written yet ({Error}); it's tried again with the next save", error.Message);
        }
    }

    // Play time older than the players' retention: the days before it, and maps not played since
    private void PruneDays(DateTimeOffset cut)
    {
        _store.Db.DeleteInChunks("history_days", "steamid, day, server", "day < @cut", ("@cut", DayKey(PanelTime.Day(cut))));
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

    // A player's play time each day from a day on (the panel's days), all servers together, the session running now included
    public Dictionary<DateOnly, long> DaysOf(string steamId, DateOnly from)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var days = _store.Db.Read(c =>
        {
            using SqliteCommand command = PanelDb.Command(c, null, "SELECT day, SUM(seconds) FROM history_days WHERE steamid = @steamid AND day >= @from GROUP BY day",
                ("@steamid", steamId), ("@from", DayKey(from)));
            using SqliteDataReader row = command.ExecuteReader();
            var found = new Dictionary<DateOnly, long>();
            while (row.Read())
                found[DayOf(row.GetInt32(0))] = row.GetInt64(1);
            return found;
        });
        List<Stretch> more;
        lock (_lock)
            more = Unwritten(now, (_, id) => id == steamId);
        TimeZoneInfo zone = PanelTime.Zone;
        foreach (Stretch s in more)
            foreach (var (day, seconds) in ByDay(s.From, s.To, zone))
                if (day >= from)
                    days[day] = days.GetValueOrDefault(day) + seconds;
        return days;
    }

    // The most played on a server from a day on (the panel's days), the sessions running now included: copies of their
    // records, most first, without those left off
    public List<(PlayerRecord Player, long Seconds)> TopOn(string server, DateOnly from, int count, Func<string, bool> leftOff)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var totals = _store.Db.Read(c =>
        {
            using SqliteCommand command = PanelDb.Command(c, null, "SELECT steamid, SUM(seconds) FROM history_days WHERE server = @server AND day >= @from GROUP BY steamid",
                ("@server", server), ("@from", DayKey(from)));
            using SqliteDataReader row = command.ExecuteReader();
            var found = new Dictionary<string, long>();
            while (row.Read())
                found[row.GetString(0)] = row.GetInt64(1);
            return found;
        });
        List<Stretch> more;
        lock (_lock)
            more = Unwritten(now, (on, _) => on.Equals(server, StringComparison.OrdinalIgnoreCase));
        TimeZoneInfo zone = PanelTime.Zone;
        foreach (Stretch s in more)
            foreach (var (day, seconds) in ByDay(s.From, s.To, zone))
                if (day >= from)
                    totals[s.SteamId] = totals.GetValueOrDefault(s.SteamId) + seconds;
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

    // A player's most played maps, with the name the server last gave each, the session running now included
    public sealed record PlayerMap(string Map, string Label, long Seconds);

    public List<PlayerMap> MapsOf(string steamId, int count)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var maps = _store.Db.Read(c =>
        {
            using SqliteCommand command = PanelDb.Command(c, null, "SELECT map, label, seconds FROM history_player_maps WHERE steamid = @steamid", ("@steamid", steamId));
            using SqliteDataReader row = command.ExecuteReader();
            var found = new Dictionary<string, PlayerMap>(StringComparer.OrdinalIgnoreCase);
            while (row.Read())
                found[row.GetString(0)] = new PlayerMap(row.GetString(0), row.GetString(1), row.GetInt64(2));
            return found;
        });
        List<Stretch> more;
        lock (_lock)
            more = Unwritten(now, (_, id) => id == steamId);
        foreach (Stretch s in more.Where(s => s.Map.Length > 0))
        {
            PlayerMap was = maps.GetValueOrDefault(s.Map) ?? new PlayerMap(s.Map, "", 0);
            maps[s.Map] = was with { Label = s.Label.Length > 0 ? s.Label : was.Label, Seconds = was.Seconds + (long)(s.To - s.From).TotalSeconds };
        }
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
