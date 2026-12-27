using System.Text.Json;
using System.Text.RegularExpressions;
using GmmPanel.Protocol;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// What the panel remembers about the servers, in panel.db's history_* tables: player counts (a sample every 5 minutes, for
// the graphs), every player seen (names, first and last seen, play time: from each status's roster), the chat log (as the
// agent sends it) and the maps each server played. How long chat, counts and players are kept is the Panel page's Retention
// (panel.json); Prune applies it.
// Players are also held in memory, as the boards, places and play time read them all the time: a change marks the player,
// and only the players marked are written, with their days and maps, every 2 minutes and when the panel stops (Save). Chat,
// counts and maps are written as they come and read with SQL. Who's on, and how their time is counted: History.Visits.cs.
// _lock guards only what's in memory; the database is read and written once it's let go, so a page reading a month of chat
// never holds up an agent's status, nor the other way round. _save (always taken before _lock) keeps what's half in memory
// and half in the tables (players, days, maps) from being written twice at once, or read while it's on its way from one to
// the other.
// Before panel.db the history was files in data/history; that folder, when there is one (an older panel's, or an old backup
// restored), goes into these tables when the panel starts and is then deleted (Import).
public sealed partial class History : IDisposable
{
    private const string Store = "history";
    private readonly PanelStore _store;
    public int ChatDays => _store.Current.Retention.ChatDays;
    private static readonly TimeSpan SampleEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PlacesEvery = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ILogger<History> _logger;
    private readonly TimeProvider _time;
    private readonly long _began;             // The running clock's zero (Moment)
    private readonly Func<TimeZoneInfo> _zone;
    private readonly object _lock = new();    // Players, who's on, samples, the maps playing now
    private readonly ReaderWriterLockSlim _save = new();
    private readonly Dictionary<string, PlayerRecord> _players;
    private readonly HashSet<string> _changed = new();   // Players changed since they were last written
    private readonly Dictionary<string, TimeSpan> _sampledAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly ITimer _timer;
    private bool _stopped;   // Under _lock: Stop has run

    // The tables. Times are Unix milliseconds (UTC); a player's names, servers and time per server are JSON, as only the
    // panel's memory looks inside them. Server names match in any case, as their folders did
    private static readonly string[] Schema =
    {
        """
        CREATE TABLE history_players (steamid TEXT PRIMARY KEY, name TEXT NOT NULL, names TEXT NOT NULL, first_seen INTEGER NOT NULL,
            last_seen INTEGER NOT NULL, seconds INTEGER NOT NULL, sessions INTEGER NOT NULL, servers TEXT NOT NULL,
            server_seconds TEXT NOT NULL, week TEXT NOT NULL, week_seconds INTEGER NOT NULL, country TEXT NOT NULL);
        CREATE TABLE history_counts (server TEXT NOT NULL COLLATE NOCASE, at INTEGER NOT NULL, players INTEGER NOT NULL,
            max_players INTEGER NOT NULL, PRIMARY KEY (server, at)) WITHOUT ROWID;
        CREATE INDEX history_counts_at ON history_counts (at);
        CREATE TABLE history_chat (id INTEGER PRIMARY KEY, server TEXT NOT NULL COLLATE NOCASE, at INTEGER NOT NULL,
            steamid TEXT NOT NULL, name TEXT NOT NULL, team TEXT NOT NULL, text TEXT NOT NULL, team_only INTEGER NOT NULL);
        CREATE INDEX history_chat_at ON history_chat (at);
        CREATE INDEX history_chat_server ON history_chat (server, at);
        CREATE INDEX history_chat_steamid ON history_chat (steamid, at);
        CREATE TABLE history_maps (id INTEGER PRIMARY KEY, server TEXT NOT NULL COLLATE NOCASE, map TEXT NOT NULL, label TEXT NOT NULL,
            mode TEXT NOT NULL, started INTEGER NOT NULL, ended INTEGER, peak INTEGER NOT NULL);
        CREATE INDEX history_maps_server ON history_maps (server);
        """,
        // 2: chat's folded copy for search (PanelDb.Fold). Lines from before it are folded in the background once the panel
        // starts (DataCleanup, RefoldChat); "" until then
        "ALTER TABLE history_chat ADD COLUMN find TEXT NOT NULL DEFAULT '';",
        // 3: play time by day and by map (History.Days.cs). Filled from here on: no session from before was kept to fill them from
        DaysSchema,
        // 4: where a player was last and since when, so a visit goes on over a restart of the panel
        """
        ALTER TABLE history_players ADD COLUMN last_server TEXT NOT NULL DEFAULT '';
        ALTER TABLE history_players ADD COLUMN visit_start INTEGER NOT NULL DEFAULT 0;
        """,
        // 5: how much of a play someone was on for. Plays from before it was kept have none until the start works it out from
        // the player counts (CountOlderPlays)
        "ALTER TABLE history_maps ADD COLUMN seconds INTEGER;",
        // 6: when someone was last on during a play, worked out the same way for those from before
        "ALTER TABLE history_maps ADD COLUMN last_on INTEGER;"
    };

    private const string PlayerColumns = "steamid, name, names, first_seen, last_seen, seconds, sessions, servers, server_seconds, week, week_seconds, country, last_server, visit_start";
    private const string WritePlayerSql = $"INSERT OR REPLACE INTO history_players ({PlayerColumns}) VALUES (@steamid, @name, @names, @first, @last, @seconds, @sessions, @servers, @serverSeconds, @week, @weekSeconds, @country, @lastServer, @visitStart)";
    private const string AddCountSql = "INSERT OR REPLACE INTO history_counts (server, at, players, max_players) VALUES (@server, @at, @players, @max)";
    private const string AddChatSql = "INSERT INTO history_chat (server, at, steamid, name, team, text, team_only, find) VALUES (@server, @at, @steamid, @name, @team, @text, @teamOnly, @find)";
    private const string AddMapSql = "INSERT INTO history_maps (server, map, label, mode, started, ended, peak, seconds, last_on) VALUES (@server, @map, @label, @mode, @started, @ended, @peak, @seconds, @lastOn)";

    // lifetime: the panel stopping (an update, a restart) ends the sessions and maps running then, as the host begins to stop,
    // before the links close and while there's still time to write them (Docker stops a container after 10 seconds). time and
    // zone: the clock, and the zone days and weeks are in (the panel's), unless a test brings its own
    public History(PanelStore store, ILogger<History> logger, IHostApplicationLifetime? lifetime = null, TimeProvider? time = null, Func<TimeZoneInfo>? zone = null)
    {
        _store = store;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _began = _time.GetTimestamp();
        _zone = zone ?? (() => PanelTime.Zone);
        store.Db.Ensure(Store, Schema);
        store.Db.Import(Store, Store, Import);
        _players = Load();
        CountOlderPlays();
        GoOnFromBefore();
        _timer = _time.CreateTimer(_ => Tick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));
        lifetime?.ApplicationStopping.Register(Stop);
    }

    // Chat from before its folded copy was kept (an upgraded panel): folded by DataCleanup, a minute after start
    internal int RefoldChat(CancellationToken stop = default)
    {
        try
        {
            int done = _store.Db.Refold("history_chat", "text, name", row => ChatFind(row.GetString(2), row.GetString(1)), stop);
            if (done > 0)
                _logger.LogInformation("History: {Count} chat lines made searchable the new way", done);
            return done;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _logger.LogWarning("History: chat couldn't be made searchable yet ({Error}); it's tried again at the next start", error.Message);
            return 0;
        }
    }

    public sealed class PlayerRecord
    {
        public string SteamId { get; set; } = "";
        public string Name { get; set; } = "";
        public List<string> Names { get; set; } = new();         // Up to 10, newest first
        public DateTimeOffset FirstSeen { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public long Seconds { get; set; }                       // As far as it's counted (Count); History.Seconds adds what's played since
        public int Sessions { get; set; }                       // Visits: back on the same server within Away is the same one
        public List<string> Servers { get; set; } = new();
        public Dictionary<string, long> ServerSeconds { get; set; } = new();   // Per server (counted since the panel began keeping them), for "Plays on"
        public string Week { get; set; } = "";              // The ISO week WeekSeconds counts (2026-W46), in the panel's time zone
        public long WeekSeconds { get; set; }               // As far as it's counted; History.WeekSeconds adds what's played since
        public string Country { get; set; } = "";           // The last country the agent looked up (ISO alpha-2), for "Player countries"
        public string LastServer { get; set; } = "";        // Where they're on, or were last, and since when
        public DateTimeOffset VisitStart { get; set; }
    }

    public sealed record ChatLine(DateTimeOffset At, string SteamId, string Name, string Team, string Text, bool TeamOnly, string Server = "");

    // ---------- From the agents ----------

    public void OnStatus(string server, StatusSnapshot status)
    {
        Moment now = Now();
        bool sample = false, maps;
        lock (_lock)
        {
            if (_stopped)
                return;   // Stopping: what Stop ended stays ended
            if (!_sampledAt.TryGetValue(server, out TimeSpan last) || now.Clock - last >= SampleEvery)
            {
                _sampledAt[server] = now.Clock;
                sample = true;
            }
            // Its link stayed, but it said nothing for too long (it hung): as if it had gone and come back
            if (_heard.TryGetValue(server, out TimeSpan heard) && now.Clock - heard > Away)
                Gone(server, heard, now);
            maps = TrackMap(server, status, now) || _ended.Count > 0;
            _heard[server] = now.Clock;
            if (status.Roster != null)
            {
                if (!_online.TryGetValue(server, out var online))
                    _online[server] = online = new();
                var here = status.Roster.Where(p => IsSteamId(p.SteamId)).GroupBy(p => p.SteamId).ToDictionary(g => g.Key, g => g.First());
                foreach (var (steamId, entry) in here)
                {
                    PlayerRecord record = Record(steamId, now.Utc);
                    if (!online.ContainsKey(steamId))
                        Arrive(server, online, record, now);
                    record.LastSeen = now.Utc;
                    Rename(record, entry.Name);
                    if (entry.Country is { Length: 2 } country && country.All(char.IsAsciiLetter))
                        record.Country = country.ToUpperInvariant();
                    if (!record.Servers.Contains(server, StringComparer.OrdinalIgnoreCase))
                        record.Servers.Add(server);
                    _changed.Add(steamId);
                }
                foreach (string gone in online.Keys.Where(id => !here.ContainsKey(id)).ToList())
                    Leave(server, gone, now.Clock, now);
            }
        }
        // The database once the lock is free
        if (sample)
            Write(server, (c, t) => RunOnce(c, t, AddCountSql, server, now.Utc.ToUnixTimeMilliseconds(), status.Players, status.MaxPlayers));
        if (maps)
            SaveMaps(server);
    }

    // ---------- Recent maps: each map a server played, how long and its busiest moment ----------

    private static void TrimMaps(SqliteConnection c, SqliteTransaction t, string server) => PanelDb.Execute(c, t,
        "DELETE FROM history_maps WHERE server = @server AND id < (SELECT MIN(id) FROM (SELECT id FROM history_maps WHERE server = @server ORDER BY id DESC LIMIT @keep))",
        ("@server", server), ("@keep", KeepMaps + 1));

    // The newest first: the one playing now (no End), then the last ones played
    public List<MapPlay> RecentMaps(string server, int count) => AllMaps("WHERE server = @server ORDER BY id DESC LIMIT @count", ("@server", server), ("@count", count + 1))
        .Where(m => m.Server.Equals(server, StringComparison.OrdinalIgnoreCase)).Select(m => m.Play).Take(count).ToList();

    // The plays on now on every server, then the ones asked for from the map log without those
    private List<(string Server, MapPlay Play)> AllMaps(string rest, params (string Name, object? Value)[] parameters)
    {
        Moment now = Now();
        _save.EnterReadLock();
        try
        {
            var log = _store.Db.Read(c => Maps(c, rest, parameters));
            lock (_lock)
            {
                var rows = _mapNow.Values.Select(p => p.Row).ToHashSet();
                return _mapNow.Select(m => (m.Key, m.Value.As(now, Until(m.Key, now), over: false))).Concat(log.Where(m => !rows.Contains(m.Id)).Select(m => (m.Server, m.Play))).ToList();
            }
        }
        finally
        {
            _save.ExitReadLock();
        }
    }

    // Stats' Maps board: every map in the servers' map logs (the newest KeepMaps plays each, and the ones playing now), with
    // its time played, how many times, its busiest moment and when someone last played it. Only plays someone was there for, and only
    // while they were (MapPlay.Seconds), as TopMaps and ModeTimes: a map doesn't win by standing empty through the night
    public sealed record MapTotal(string Map, string Label, long Seconds, int Plays, int Peak, DateTimeOffset Last);

    public List<MapTotal> MapTotals()
    {
        List<MapPlay> plays = AllMaps("ORDER BY id DESC").Select(m => m.Play).Where(p => p.Peak > 0).ToList();
        DateTimeOffset now = _time.GetUtcNow();
        return plays.GroupBy(p => p.Map, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MapTotal(g.Key, g.First().Label, g.Sum(p => p.Seconds ?? 0), g.Count(), g.Max(p => p.Peak), g.Max(p => p.LastOn ?? p.End ?? now)))
            .ToList();
    }

    // The Servers page: the maps these servers played most since a time. Of a play that was on then already, what came after
    // is by the server's player counts
    public List<MapTotal> TopMaps(IEnumerable<string> servers, DateTimeOffset since, int count)
    {
        DateTimeOffset now = _time.GetUtcNow();
        long Since(string server, MapPlay p) => p.Start >= since || p.Seconds is not > 0 ? p.Seconds ?? 0
            : Math.Min(p.Seconds.Value, SecondsOn(server, since, p.End ?? now));
        return servers.SelectMany(server => RecentMaps(server, KeepMaps).Where(p => (p.End ?? now) > since).Select(p => (Play: p, Seconds: Since(server, p))))
            .Where(p => p.Seconds > 0)
            .GroupBy(p => p.Play.Map, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MapTotal(g.Key, g.First().Play.Label, g.Sum(p => p.Seconds), g.Count(), g.Max(p => p.Play.Peak), g.Max(p => p.Play.LastOn ?? p.Play.End ?? now)))
            .OrderByDescending(m => m.Seconds).ThenBy(m => m.Map, StringComparer.OrdinalIgnoreCase).Take(count).ToList();
    }

    // How long each mode was played there with someone on, in seconds, by the name players see, from the same newest plays
    public Dictionary<string, long> ModeTimes(IEnumerable<string> servers) =>
        servers.SelectMany(server => RecentMaps(server, KeepMaps)).Where(p => p.Peak > 0)
            .GroupBy(p => p.Mode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Seconds ?? 0), StringComparer.OrdinalIgnoreCase);

    // How long someone was on a server in a stretch, by its player counts: each one with someone on stands for the 5 minutes
    // until the next (SampleEvery)
    private long SecondsOn(string server, DateTimeOffset from, DateTimeOffset to) => _store.Db.Read(c => PanelDb.Scalar<long>(c, null,
        "SELECT COUNT(*) FROM history_counts WHERE server = @server AND at >= @from AND at < @to AND players > 0",
        ("@server", server), ("@from", from.ToUnixTimeMilliseconds()), ("@to", to.ToUnixTimeMilliseconds()))) * (long)SampleEvery.TotalSeconds;

    // Plays from before their time with someone on was kept (an older panel's, or its backup restored): worked out once, as the
    // panel starts, from the player counts as SecondsOn does. Without counts from then (Retention) it's 0: how long the play ran
    // says nothing, as it may have stood empty all night. When someone was last on comes from the same counts, else it's when
    // the play ended
    private void CountOlderPlays()
    {
        try
        {
            int older = 0;
            _store.Db.Write((c, t) => older = PanelDb.Execute(c, t, """
                UPDATE history_maps SET seconds = max(0, min(coalesce(ended - started, 0) / 1000, @every *
                    (SELECT COUNT(*) FROM history_counts AS c WHERE c.server = history_maps.server AND c.at >= started AND c.at < ended AND c.players > 0)))
                WHERE seconds IS NULL
                """, ("@every", (long)SampleEvery.TotalSeconds)));
            _store.Db.Write((c, t) => PanelDb.Execute(c, t, """
                UPDATE history_maps SET last_on = coalesce(
                    (SELECT min(max(c.at) + @every, history_maps.ended) FROM history_counts AS c WHERE c.server = history_maps.server AND c.at >= started AND c.at < ended AND c.players > 0),
                    ended, started)
                WHERE last_on IS NULL AND peak > 0
                """, ("@every", (long)SampleEvery.TotalMilliseconds)));
            if (older > 0)
                _logger.LogInformation("History: how long someone was on is worked out for {Count} older plays of the map log", older);
        }
        catch (SqliteException error)
        {
            _logger.LogWarning("History: older maps' play time couldn't be worked out ({Error}). It's tried again at the next start", error.Message);
        }
    }

    private static List<(long Id, string Server, MapPlay Play)> Maps(SqliteConnection c, string rest, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = PanelDb.Command(c, null, "SELECT map, label, mode, started, ended, peak, id, server, seconds, last_on FROM history_maps " + rest, parameters);
        using SqliteDataReader row = command.ExecuteReader();
        var plays = new List<(long, string, MapPlay)>();
        while (row.Read())
            plays.Add((row.GetInt64(6), row.GetString(7),
                new MapPlay(row.GetString(0), row.GetString(1), row.GetString(2), At(row.GetInt64(3)), row.IsDBNull(4) ? null : At(row.GetInt64(4)), row.GetInt32(5), row.IsDBNull(8) ? null : row.GetInt64(8),
                    row.IsDBNull(9) ? null : At(row.GetInt64(9)))));
        return plays;
    }

    // A server's link ended (or the server was removed): everyone on leaves now, and its map ends with the last status, as
    // nobody knows what it played after
    public void OnOffline(string server)
    {
        Moment now = Now();
        lock (_lock)
        {
            if (_stopped)
                return;
            Gone(server, _heard.GetValueOrDefault(server, now.Clock), now);
        }
        SaveMaps(server);
    }

    public void OnChat(string server, ChatMessage message)
    {
        if (!IsSteamId(message.SteamId) || message.Text.Length == 0)
            return;
        DateTimeOffset at = message.At == default ? _time.GetUtcNow() : message.At;
        string name = Clip(message.Name, 64), text = Clip(message.Text, 256);
        Write(server, (c, t) => RunOnce(c, t, AddChatSql, server, at.ToUnixTimeMilliseconds(), message.SteamId,
            name, Clip(message.Team, 12), text, message.TeamOnly, ChatFind(name, text)));
    }

    // What a chat search looks in: the line and who wrote it, folded (PanelDb.Fold)
    private static string ChatFind(string? name, string? text) => PanelDb.Fold(text, name);

    // ---------- For the pages ----------

    // Samples since a time, oldest first
    public List<(DateTimeOffset At, int Players, int Max)> Counts(string server, DateTimeOffset since) => _store.Db.Read(c =>
    {
        using SqliteCommand command = PanelDb.Command(c, null, "SELECT at, players, max_players FROM history_counts WHERE server = @server AND at >= @since ORDER BY at",
            ("@server", server), ("@since", since.ToUnixTimeMilliseconds()));
        using SqliteDataReader row = command.ExecuteReader();
        var result = new List<(DateTimeOffset, int, int)>();
        while (row.Read())
            result.Add((At(row.GetInt64(0)), row.GetInt32(1), row.GetInt32(2)));
        return result;
    });

    // When a server last counted its players: about when it went offline, for one that hasn't connected since the panel started
    public DateTimeOffset? LastCount(string server) => _store.Db.Read<DateTimeOffset?>(c =>
    {
        using SqliteCommand command = PanelDb.Command(c, null, "SELECT MAX(at) FROM history_counts WHERE server = @server", ("@server", server));
        return command.ExecuteScalar() is long at ? At(at) : null;
    });

    public PlayerRecord? Player(string steamId)
    {
        lock (_lock)
            return _players.TryGetValue(steamId, out PlayerRecord? record) ? Copy(record) : null;
    }

    // Where a player is now and since when (null: not on)
    public (string Server, DateTimeOffset Since)? OnlineNow(string steamId)
    {
        Moment now = Now();
        lock (_lock)
            return On(steamId) is { } on ? (on.Server, now.At(on.Visit.Started)) : null;
    }

    public Dictionary<string, DateTimeOffset> OnlineOn(string server)
    {
        Moment now = Now();
        lock (_lock)
            return _online.TryGetValue(server, out var online) ? online.ToDictionary(v => v.Key, v => now.At(v.Value.Started)) : new();
    }

    // This week, from Monday in the panel's time zone: its name in the records, and when it began
    private readonly record struct Week(string Name, DateTimeOffset Start)
    {
        public static Week Of(Moment now)
        {
            DateOnly today = now.Day(now.Utc);
            return new(PanelTime.WeekOf(today), PanelTime.FromLocal(PanelTime.Monday(today).ToDateTime(TimeOnly.MinValue), now.Zone));
        }
    }

    // What play time needs of a player: what's in their record, and what they've played since (null: not on)
    private readonly record struct Time(string SteamId, long Seconds, string Week, long WeekSeconds, Rest? Rest)
    {
        public static Time Of(PlayerRecord record, Rest? rest) => new(record.SteamId, record.Seconds, record.Week, record.WeekSeconds, rest);

        public long Total => Seconds + (Rest?.Seconds ?? 0);
        public long In(Week week) => (Week == week.Name ? WeekSeconds : 0) + (Rest?.Since(week.Start) ?? 0);
        public long Played(Week? week) => week is { } one ? In(one) : Total;
    }

    // A player as they stand now: of a copy a page has held a while, the record it was copied from
    private Time TimeOf(PlayerRecord record, Moment now)
    {
        lock (_lock)
            return Time.Of(_players.GetValueOrDefault(record.SteamId) ?? record, RestOf(record.SteamId, now));
    }

    // Total play time, and this week's
    public long Seconds(PlayerRecord record) => TimeOf(record, Now()).Total;

    public long WeekSeconds(PlayerRecord record)
    {
        Moment now = Now();
        return TimeOf(record, now).In(Week.Of(now));
    }

    // The week's most played, and the people seen for the first time since a time (newest first)
    // hidden: people whose profile is hidden; they're counted but never named
    // Not someone with less than a minute: nobody is on top with "0 minutes", as on a new site or just after the week begins
    public List<(PlayerRecord Player, long Seconds)> TopThisWeek(int count, Func<string, bool> hidden) => Board(true, hidden).TakeWhile(p => p.Value >= 60).Take(count).ToList();

    public (int Count, List<PlayerRecord> Latest) NewSince(DateTimeOffset since, int count, Func<string, bool> hidden)
    {
        lock (_lock)
        {
            var fresh = _players.Values.Where(p => p.FirstSeen >= since).OrderByDescending(p => p.FirstSeen).ToList();
            return (fresh.Count, fresh.Where(p => !hidden(p.SteamId)).Take(count).Select(Copy).ToList());
        }
    }

    // Player countries: players seen since a time (on one server, or all), counted by country, most first.
    // Countries with fewer than MinPerCountry players fold into "" (Other), so no one stands out on a small server.
    public const int MinPerCountry = 3;
    public (List<(string Country, int Players)> Countries, int Other, int Total) Countries(string? server, DateTimeOffset since)
    {
        List<string> codes;
        lock (_lock)
            codes = _players.Values
                .Where(p => p.LastSeen >= since && p.Country.Length == 2 && (server == null || p.Servers.Contains(server, StringComparer.OrdinalIgnoreCase)))
                .Select(p => p.Country).ToList();
        var counted = codes.GroupBy(c => c).Select(g => (Country: g.Key, Players: g.Count())).OrderByDescending(c => c.Players).ThenBy(c => c.Country).ToList();
        var shown = counted.Where(c => c.Players >= MinPerCountry).ToList();
        return (shown, codes.Count - shown.Sum(c => c.Players), codes.Count);
    }

    // How many different players were seen since a time (the dashboard's "this week")
    public int SeenSince(DateTimeOffset since)
    {
        lock (_lock)
            return _players.Values.Count(p => p.LastSeen >= since);
    }

    // Where a player plays most (their public profile): every server they've been on, the most hours first
    public List<(string Server, long Seconds)> ServersByTime(PlayerRecord record)
    {
        Moment now = Now();
        lock (_lock)
        {
            record = _players.GetValueOrDefault(record.SteamId) ?? record;
            Rest? rest = RestOf(record.SteamId, now);
            return record.Servers.Select(s => (s, record.ServerSeconds.GetValueOrDefault(s) + (s.Equals(rest?.Server, StringComparison.OrdinalIgnoreCase) ? rest!.Value.Seconds : 0)))
                .OrderByDescending(x => x.Item2).ToList();
        }
    }

    // Everyone seen, for the Stats page's leaderboards (copies; the caller sorts and pages)
    public List<PlayerRecord> All()
    {
        lock (_lock)
            return _players.Values.Select(Copy).ToList();
    }

    // A play-time board (Stats): everyone with time, all time or this week, most first, without those left off (hidden profiles).
    // One pass under the lock; only players with time are copied, and who's left off is asked after
    public List<(PlayerRecord Player, long Value)> Board(bool week, Func<string, bool> leftOff)
    {
        Moment now = Now();
        Week? from = week ? Week.Of(now) : null;
        List<(PlayerRecord Player, long Value)> rows;
        lock (_lock)
        {
            var rests = Rests(now);
            rows = _players.Values.Select(p => (Player: p, Value: Time.Of(p, rests.GetValueOrDefault(p.SteamId)).Played(from)))
                .Where(x => x.Value > 0).Select(x => (Player: Copy(x.Player), x.Value)).ToList();
        }
        return rows.Where(x => !leftOff(x.Player.SteamId)).OrderByDescending(x => x.Value).ToList();
    }

    // The boards (all time, this week, newest) and each player's place on them, for Stats and profiles: worked out at most
    // once a minute (PlacesEvery) and shared by every look, not a whole board sorted and copied per page. Who's left off
    // counts as it was then; the players asked about are checked as they are now, so a profile hidden since isn't shown
    public sealed record BoardEntry(string SteamId, long Value, string Name, DateTimeOffset FirstSeen);
    private sealed record Boards(TimeSpan At, Func<string, bool> LeftOff, BoardEntry[] Total, BoardEntry[] Week, BoardEntry[] Newest,
        Dictionary<string, int> TotalPlaces, Dictionary<string, int> WeekPlaces);
    private readonly object _placesLock = new();
    private Boards? _boards;

    private Boards Ranked(Func<string, bool> leftOff)
    {
        lock (_placesLock)
        {
            // Delegates are equal when they're the same method on the same object (UserPrefs.IsHidden)
            if (_boards is not { } known || _time.GetElapsedTime(_began) - known.At >= PlacesEvery || !known.LeftOff.Equals(leftOff))
                _boards = WorkOutBoards(leftOff);
            return _boards;
        }
    }

    // A player's place on a board (their profiles), or null when they're not on it
    public int? Place(string steamId, bool week, Func<string, bool> leftOff)
    {
        if (leftOff(steamId))
            return null;
        Boards boards = Ranked(leftOff);
        return (week ? boards.WeekPlaces : boards.TotalPlaces).TryGetValue(steamId, out int place) ? place : null;
    }

    // A page of a board for Stats ("played", "week" or "newest", else null): its rows with their place on the whole board
    // (kept when searching by name or SteamID), and how many match. Only the page's players are copied. Everyone may search
    // here, so only the name they go by now finds them: a former one is for staff (Players)
    public (List<(PlayerRecord Player, long Value, int Place)> Rows, int Total)? BoardPage(string board, string search, int page, int pageSize, Func<string, bool> leftOff)
    {
        Boards boards = Ranked(leftOff);
        BoardEntry[]? list = board switch { "played" => boards.Total, "week" => boards.Week, "newest" => boards.Newest, _ => null };
        if (list == null)
            return null;
        var matches = list.Select((entry, i) => (Entry: entry, Place: i + 1))
            .Where(x => (search.Length == 0 || x.Entry.SteamId == search || x.Entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                && !leftOff(x.Entry.SteamId))
            .ToList();
        var rows = new List<(PlayerRecord, long, int)>();
        lock (_lock)
            foreach (var (entry, place) in matches.Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize))
                if (_players.TryGetValue(entry.SteamId, out PlayerRecord? record))
                    rows.Add((Copy(record), entry.Value, place));
        return (rows, matches.Count);
    }

    // As Board orders them (most first; a tie keeps the players' order), from what's taken under the lock: each player's
    // times, name and first sighting, no full copies
    private Boards WorkOutBoards(Func<string, bool> leftOff)
    {
        Moment now = Now();
        Week thisWeek = Week.Of(now);
        (Time Time, string Name, DateTimeOffset FirstSeen)[] players;
        lock (_lock)
        {
            var rests = Rests(now);
            players = _players.Values.Select(p => (Time.Of(p, rests.GetValueOrDefault(p.SteamId)), p.Name, p.FirstSeen)).ToArray();
        }
        var shown = players.Where(p => !leftOff(p.Time.SteamId)).ToList();
        BoardEntry[] Board(bool week) => shown.Select(p => new BoardEntry(p.Time.SteamId, p.Time.Played(week ? thisWeek : null), p.Name, p.FirstSeen)).Where(x => x.Value > 0)
            .OrderByDescending(x => x.Value).ToArray();
        static Dictionary<string, int> Places(BoardEntry[] board) => board.Select((x, i) => (x.SteamId, Place: i + 1)).ToDictionary(x => x.SteamId, x => x.Place);
        BoardEntry[] total = Board(false), week = Board(true);
        BoardEntry[] newest = shown.OrderByDescending(p => p.FirstSeen).Select(p => new BoardEntry(p.Time.SteamId, 0, p.Name, p.FirstSeen)).ToArray();
        return new Boards(now.Clock, leftOff, total, week, newest, Places(total), Places(week));
    }

    // allow: the servers the viewer may see (null: all); a player shows when seen on one of them
    public (List<PlayerRecord> Rows, int Total) Players(string search, int page, int pageSize, Func<string, bool>? allow = null, string sort = "", string onlyServer = "")
    {
        Moment now = Now();
        lock (_lock)
        {
            long Total(PlayerRecord p) => Time.Of(p, RestOf(p.SteamId, now)).Total;
            IEnumerable<PlayerRecord> rows = _players.Values;
            if (allow != null)
                rows = rows.Where(p => p.Servers.Any(allow));
            if (search.Length > 0)
                rows = rows.Where(p => p.SteamId == search || p.Names.Any(n => n.Contains(search, StringComparison.OrdinalIgnoreCase)));
            // Moderate's server picker: people seen on that one
            if (onlyServer.Length > 0)
                rows = rows.Where(p => p.Servers.Contains(onlyServer, StringComparer.OrdinalIgnoreCase));
            // Last seen first, unless a header asked for another order ("-key" = descending; Player history's headers)
            bool desc = sort.StartsWith('-');
            var list = sort.TrimStart('-') switch
            {
                "name" => (desc ? rows.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase) : rows.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)).ToList(),
                "first" => (desc ? rows.OrderByDescending(p => p.FirstSeen) : rows.OrderBy(p => p.FirstSeen)).ToList(),
                "played" => (desc ? rows.OrderByDescending(Total) : rows.OrderBy(Total)).ToList(),
                "last" when !desc => rows.OrderBy(p => p.LastSeen).ToList(),
                _ => rows.OrderByDescending(p => p.LastSeen).ToList()
            };
            return (list.Skip((page - 1) * pageSize).Take(pageSize).Select(Copy).ToList(), list.Count);
        }
    }

    // The chat log, newest first: one server or all, a SteamID or a text search (any case, in any alphabet), from a time.
    // Each server is read through its own index, newest first and only as far as the page needs, then the servers' lines are
    // merged; a SteamID reads its own index instead, as it finds fewer lines. Nothing here takes the lock. A text search's count
    // stops past PanelDb.CountCap, and so do its pages, so no search reads further than that into the log
    public (List<ChatLine> Rows, int Total) Chat(string? server, string? steamId, string search, int page, int pageSize, Func<string, bool>? allow = null, DateTimeOffset? since = null) => _store.Db.Read(c =>
    {
        if (search.Length > 0)
            page = Math.Clamp(page, 1, PanelDb.CountCap / Math.Max(pageSize, 1) + 1);
        var filters = ChatFilters(c, server, steamId, search, allow, since);
        var rows = ChatRead(c, filters, null, true, page * pageSize).Skip((page - 1) * pageSize).Take(pageSize).Select(f => f.Line).ToList();
        return (rows, page == 1 && rows.Count < pageSize ? rows.Count : ChatCount(c, filters, search));   // All on one page: counted already
    });

    // The same newest first by Keyset (Moderate's chat log): the first page, or on from a line toward older or newer ones, so a
    // deep page reads only its own lines from each server, however far back it is. The count is as Chat's
    public (KeysetPage<ChatLine> Page, int Total) ChatPage(string? steamId, string search, int pageSize, Func<string, bool>? allow = null, DateTimeOffset? since = null,
        Keyset? older = null, Keyset? newer = null) => _store.Db.Read(c =>
    {
        var filters = ChatFilters(c, null, steamId, search, allow, since);
        KeysetPage<ChatLine> page = KeysetPage<ChatLine>.Read((from, towardOlder, take) => ChatRead(c, filters, from, towardOlder, take)
            .Select(f => (f.Key, f.Line)).ToList(), newestFirst: true, pageSize, older, newer);
        return (page, page.First && page.Older == null ? page.Rows.Count : ChatCount(c, filters, search));
    });

    // Each server's filter (its WHERE and values): the one asked for, those the viewer may see, or all at once (one filter)
    private static List<(string Filter, (string, object?)[] Args)> ChatFilters(SqliteConnection c, string? server, string? steamId, string search, Func<string, bool>? allow, DateTimeOffset? since)
    {
        List<string?> servers = server != null ? new() { server } : allow != null ? ChatServers(c).ToList<string?>() : new() { null };
        if (allow != null)
            servers.RemoveAll(s => !allow(s!));
        var where = new List<string>();
        var parameters = new List<(string Name, object? Value)>();
        if (steamId != null)
        {
            where.Add("steamid = @steamid");
            parameters.Add(("@steamid", steamId));
        }
        if (since != null)
        {
            where.Add("at >= @since");
            parameters.Add(("@since", since.Value.ToUnixTimeMilliseconds()));
        }
        if (search.Length > 0)
        {
            // The folded copy, by SQLite's own instr (any case, any alphabet); a line from before it was kept, by LIKE until
            // it's folded (RefoldChat)
            where.Add("(instr(find, @folded) > 0 OR steamid = @search OR (find = '' AND (text LIKE @like ESCAPE '\\' OR name LIKE @like ESCAPE '\\')))");
            parameters.Add(("@search", search));
            parameters.Add(("@folded", PanelDb.Fold(search)));
            parameters.Add(("@like", PanelDb.Like(search)));
        }
        return servers.Select(name =>
        {
            // "+server" keeps SQLite on the SteamID's index rather than the server's
            var terms = name == null ? where : where.Append(steamId != null ? "+server = @server" : "server = @server").ToList();
            var args = name == null ? parameters : parameters.Append(("@server", name)).ToList();
            return (terms.Count > 0 ? " WHERE " + string.Join(" AND ", terms) : "", args.ToArray());
        }).ToList();
    }

    // A text search reads every line, so it's counted up to the cap ("Over 10,000"); the rest, through the indexes, in full
    private static int ChatCount(SqliteConnection c, List<(string Filter, (string, object?)[] Args)> filters, string search) =>
        filters.Aggregate(0, (total, f) => search.Length > 0
            ? Math.Min(PanelDb.CountCap + 1, total + PanelDb.CountUpTo(c, "FROM history_chat" + f.Filter, f.Args))
            : total + (int)PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM history_chat" + f.Filter, f.Args));

    // Up to take lines from each server, newest first (older) or oldest first, past from when there is one; merged into one
    // list in that order and cut to take. Each server reads through its own index, only as far as the page needs
    private static List<(Keyset Key, ChatLine Line)> ChatRead(SqliteConnection c, List<(string Filter, (string, object?)[] Args)> filters, Keyset? from, bool older, int take)
    {
        var found = new List<(Keyset Key, ChatLine Line)>();
        foreach (var (filter, args) in filters)
        {
            string past = from is { } key ? (filter.Length > 0 ? " AND " : " WHERE ") + key.Past(older) : "";
            using SqliteCommand command = PanelDb.Command(c, null, $"SELECT id, server, at, steamid, name, team, text, team_only FROM history_chat{filter}{past} ORDER BY {Keyset.Order(older)} LIMIT @needed",
                [.. args, .. from?.Args ?? [], ("@needed", take)]);
            using SqliteDataReader row = command.ExecuteReader();
            while (row.Read())
                found.Add((new Keyset(row.GetInt64(2), row.GetInt64(0)), new ChatLine(At(row.GetInt64(2)), row.GetString(3), row.GetString(4), row.GetString(5), row.GetString(6), row.GetInt64(7) != 0, row.GetString(1))));
        }
        var ordered = older ? found.OrderByDescending(f => f.Key.At).ThenByDescending(f => f.Key.Id) : found.OrderBy(f => f.Key.At).ThenBy(f => f.Key.Id);
        return ordered.Take(take).ToList();
    }

    // The servers with chat: each the next name in the server index after the one before, so it isn't a read of every line
    private static List<string> ChatServers(SqliteConnection c)
    {
        using SqliteCommand command = PanelDb.Command(c, null, """
            WITH RECURSIVE next (server) AS (
                SELECT MIN(server) FROM history_chat
                UNION ALL
                SELECT (SELECT MIN(server) FROM history_chat WHERE server > next.server) FROM next WHERE next.server IS NOT NULL)
            SELECT server FROM next WHERE server IS NOT NULL
            """);
        using SqliteDataReader row = command.ExecuteReader();
        var servers = new List<string>();
        while (row.Read())
            servers.Add(row.GetString(0));
        return servers;
    }

    // ---------- Inside ----------

    private PlayerRecord Record(string steamId, DateTimeOffset now)
    {
        if (!_players.TryGetValue(steamId, out PlayerRecord? record))
            _players[steamId] = record = new PlayerRecord { SteamId = steamId, FirstSeen = now, LastSeen = now };
        return record;
    }

    private static void Rename(PlayerRecord record, string name)
    {
        name = Clip(name, 64);
        if (name.Length == 0)
            return;
        record.Name = name;
        record.Names.Remove(name);
        record.Names.Insert(0, name);
        if (record.Names.Count > 10)
            record.Names.RemoveRange(10, record.Names.Count - 10);
    }

    // An agent's status or chat, written as it comes. A database that can't take it is logged, never thrown at the agent's
    // link; false then
    private bool Write(string server, Action<SqliteConnection, SqliteTransaction> work)
    {
        try
        {
            _store.Db.Write(work);
            return true;
        }
        catch (SqliteException error)
        {
            _logger.LogWarning("History couldn't be written for {Server}: {Error}", server, error.Message);
            return false;
        }
    }

    private void Tick()
    {
        try
        {
            Save();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("History couldn't be saved: {Error}", error.Message);
        }
        try
        {
            Prune();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _logger.LogWarning("History couldn't be cleaned up: {Error}", error.Message);
        }
    }

    // Everyone's time up to now, then what's changed since the last save: players, their days and maps, and the map log, taken
    // under the lock and written once it's let go. In one transaction, so whatever moment the power goes they agree with each
    // other. What can't be written now is kept and tried again next time
    internal void Save()
    {
        Moment now = Now();
        _save.EnterWriteLock();
        try
        {
            List<PlayerRecord> changed;
            Waiting played;
            List<(string Server, Playing Play, MapPlay As)> maps;
            lock (_lock)
            {
                foreach (string server in _online.Keys)
                    CountAll(server, now);
                foreach (var gone in _left.Where(l => now.Clock - l.Value.At > Away).ToList())
                    _left.Remove(gone.Key);
                changed = _changed.Where(_players.ContainsKey).Select(id => Copy(_players[id])).ToList();
                _changed.Clear();
                played = _played;
                _played = new();
                maps = TakeMaps(null, now);
            }
            if (changed.Count == 0 && maps.Count == 0 && played.Empty)
                return;
            try
            {
                List<(Playing, long)> rows = new();
                _store.Db.Write((c, t) =>
                {
                    using (SqliteCommand write = Statement(c, t, WritePlayerSql))
                        foreach (PlayerRecord player in changed)
                            WritePlayer(write, player);
                    WritePlayed(c, t, played);
                    rows = WriteMaps(c, t, maps);
                });
                SetRows(rows);
            }
            catch
            {
                lock (_lock)
                {
                    foreach (PlayerRecord player in changed)
                        _changed.Add(player.SteamId);
                    _played.Add(played);
                    PutBack(maps);
                }
                throw;
            }
        }
        finally
        {
            _save.ExitWriteLock();
        }
    }

    // What the Retention settings say has had its time: chat and counts by when they were written, players by when they were
    // last seen. 0 keeps it all. The map log of a server that's no longer on the panel goes as its counts do (a server's own is
    // kept short as it plays: TrimMaps). In chunks (PanelDb.DeleteInChunks), so a first cleanup of a year of chat doesn't hold up the
    // agents' statuses and sign-ins for its whole length
    internal void Prune()
    {
        Retention keep = _store.Current.Retention;
        DateTimeOffset now = _time.GetUtcNow();
        if (keep.ChatDays > 0)
            _store.Db.DeleteInChunks("history_chat", "rowid", "at < @cut", ("@cut", now.AddDays(-keep.ChatDays).ToUnixTimeMilliseconds()));
        if (keep.CountDays > 0)
        {
            long cut = now.AddDays(-keep.CountDays).ToUnixTimeMilliseconds();
            _store.Db.DeleteInChunks("history_counts", "server, at", "at < @cut", ("@cut", cut));
            _store.Db.DeleteInChunks("history_maps", "id", "started < @cut AND NOT EXISTS (SELECT 1 FROM json_each(@listed) WHERE value = server COLLATE NOCASE)",
                ("@cut", cut), ("@listed", JsonSerializer.Serialize(_store.Current.Servers.Select(s => s.Name))));
        }
        if (keep.PlayerDays == 0)
            return;
        PruneDays(now.AddDays(-keep.PlayerDays));
        List<string> gone;
        lock (_lock)
        {
            DateTimeOffset cut = now.AddDays(-keep.PlayerDays);
            gone = _players.Values.Where(p => p.LastSeen < cut).Select(p => p.SteamId).ToList();
            foreach (string id in gone)
            {
                _players.Remove(id);
                _changed.Remove(id);
            }
        }
        foreach (string[] chunk in gone.Chunk(PanelDb.Chunk))
        {
            _save.EnterWriteLock();
            try
            {
                string[] still;
                lock (_lock)
                    still = chunk.Where(id => !_players.ContainsKey(id)).ToArray();   // Not one who came back meanwhile
                _store.Db.Write((c, t) =>
                {
                    using SqliteCommand forget = Statement(c, t, "DELETE FROM history_players WHERE steamid = @steamid");
                    foreach (string id in still)
                        Run(forget, id);
                });
            }
            finally
            {
                _save.ExitWriteLock();
            }
        }
    }

    // Every player, into memory when the panel starts
    private Dictionary<string, PlayerRecord> Load() => _store.Db.Read(c =>
    {
        var players = new Dictionary<string, PlayerRecord>();
        using SqliteCommand command = PanelDb.Command(c, null, $"SELECT {PlayerColumns} FROM history_players");
        using SqliteDataReader row = command.ExecuteReader();
        while (row.Read())
            players[row.GetString(0)] = new PlayerRecord
            {
                SteamId = row.GetString(0), Name = row.GetString(1), Names = FromJson<List<string>>(row.GetString(2)), FirstSeen = At(row.GetInt64(3)),
                LastSeen = At(row.GetInt64(4)), Seconds = row.GetInt64(5), Sessions = row.GetInt32(6), Servers = FromJson<List<string>>(row.GetString(7)),
                ServerSeconds = FromJson<Dictionary<string, long>>(row.GetString(8)), Week = row.GetString(9), WeekSeconds = row.GetInt64(10), Country = row.GetString(11),
                LastServer = row.GetString(12), VisitStart = At(row.GetInt64(13))
            };
        return players;
    });

    private static void WritePlayer(SqliteCommand write, PlayerRecord p) =>
        Run(write, p.SteamId, p.Name ?? "", JsonSerializer.Serialize(p.Names ?? new(), Json), p.FirstSeen.ToUnixTimeMilliseconds(), p.LastSeen.ToUnixTimeMilliseconds(),
            p.Seconds, p.Sessions, JsonSerializer.Serialize(p.Servers ?? new(), Json), JsonSerializer.Serialize(p.ServerSeconds ?? new(), Json), p.Week ?? "", p.WeekSeconds, p.Country ?? "",
            p.LastServer ?? "", Math.Max(0, p.VisitStart.ToUnixTimeMilliseconds()));

    // data/history, from before panel.db (or an old backup's, restored). Every file the old panel wrote there: players.json,
    // and a folder per server ("_" for a name that couldn't be a folder's) with its counts-<yyyy-MM>.csv, chat/<yyyy-MM-dd>.jsonl
    // and maps.jsonl. In one transaction, each kind of row through one statement reused for all of them; PanelDb.Import then
    // deletes the folder.
    // Each kind the folder holds replaces that kind here, and only that kind: a players.json fixed and put back alone brings
    // back the players without wiping the chat since. A line that can't be read (the last may be half written) is skipped; a
    // players.json that can't be read is set aside by JsonFile (it stays in data/history) and the players here stay.
    private void Import(SqliteConnection c, SqliteTransaction t)
    {
        string root = Path.Combine(_store.DataDirectory, Store);
        string playersFile = Path.Combine(root, "players.json");
        if (File.Exists(playersFile))
        {
            List<PlayerRecord?> players = JsonFile.Load<List<PlayerRecord?>>(playersFile, Json, _logger);
            if (File.Exists(playersFile))   // Not set aside
            {
                PanelDb.Execute(c, t, "DELETE FROM history_players");
                using SqliteCommand write = Statement(c, t, WritePlayerSql);
                foreach (PlayerRecord? player in players)
                    if (player != null && IsSteamId(player.SteamId ?? ""))
                        WritePlayer(write, player);
            }
        }

        var servers = Directory.GetDirectories(root).Select(folder => (Name: Path.GetFileName(folder), Folder: folder)).ToList();
        var counts = servers.SelectMany(s => Directory.GetFiles(s.Folder, "counts-*.csv").Order(StringComparer.Ordinal).Select(file => (Server: s.Name, File: file))).ToList();
        var chat = servers.Where(s => Directory.Exists(Path.Combine(s.Folder, "chat")))
            .SelectMany(s => Directory.GetFiles(Path.Combine(s.Folder, "chat"), "*.jsonl").Order(StringComparer.Ordinal).Select(file => (Server: s.Name, File: file))).ToList();
        var maps = servers.Select(s => (Server: s.Name, File: Path.Combine(s.Folder, "maps.jsonl"))).Where(m => File.Exists(m.File)).ToList();

        // counts: "<unix seconds>,<players>,<max players>" a line
        if (counts.Count > 0)
        {
            PanelDb.Execute(c, t, "DELETE FROM history_counts");
            using SqliteCommand add = Statement(c, t, AddCountSql);
            foreach (var (server, file) in counts)
                foreach (string line in File.ReadLines(file))
                    if (line.Split(',') is [var unix, var on, var max, ..] && long.TryParse(unix, out long seconds) && int.TryParse(on, out int players) && int.TryParse(max, out int most))
                        Run(add, server, seconds * 1000, players, most);
        }
        if (chat.Count > 0)
        {
            PanelDb.Execute(c, t, "DELETE FROM history_chat");
            using SqliteCommand add = Statement(c, t, AddChatSql);
            foreach (var (server, file) in chat)
                foreach (string text in File.ReadLines(file))
                    if (Parse<ChatLine>(text) is { } line && IsSteamId(line.SteamId ?? "") && line.At != default)
                        Run(add, server, line.At.ToUnixTimeMilliseconds(), line.SteamId, line.Name ?? "", line.Team ?? "", line.Text ?? "", line.TeamOnly, ChatFind(line.Name, line.Text));
        }
        if (maps.Count > 0)
        {
            PanelDb.Execute(c, t, "DELETE FROM history_maps");
            using SqliteCommand add = Statement(c, t, AddMapSql);
            foreach (var (server, file) in maps)
            {
                foreach (string text in File.ReadLines(file))
                    if (Parse<MapPlay>(text) is { Map.Length: > 0 } play && play.Start != default)
                        Run(add, server, play.Map, play.Label ?? "", play.Mode ?? "", play.Start.ToUnixTimeMilliseconds(), play.End?.ToUnixTimeMilliseconds(), play.Peak, play.Seconds, play.LastOn?.ToUnixTimeMilliseconds());
                TrimMaps(c, t, server);
            }
        }
    }

    // A statement to run for one row or many (an import, the players changed): its parameters, in the order the SQL names
    // them, are set by Run each time
    private static SqliteCommand Statement(SqliteConnection c, SqliteTransaction t, string sql)
    {
        SqliteCommand command = PanelDb.Command(c, t, sql);
        foreach (Match name in Regex.Matches(sql, @"@\w+"))
            if (!command.Parameters.Contains(name.Value))
                command.Parameters.AddWithValue(name.Value, DBNull.Value);
        return command;
    }

    private static void Run(SqliteCommand command, params object?[] values)
    {
        for (int i = 0; i < values.Length; i++)
            command.Parameters[i].Value = values[i] ?? DBNull.Value;
        command.ExecuteNonQuery();
    }

    private static void RunOnce(SqliteConnection c, SqliteTransaction t, string sql, params object?[] values)
    {
        using SqliteCommand command = Statement(c, t, sql);
        Run(command, values);
    }

    private static DateTimeOffset At(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);

    private static T FromJson<T>(string json) where T : new()
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json) ?? new T();
        }
        catch (JsonException)
        {
            return new T();
        }
    }

    private static T? Parse<T>(string line) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(line, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PlayerRecord Copy(PlayerRecord r) => new()
    {
        SteamId = r.SteamId, Name = r.Name, Names = r.Names.ToList(), FirstSeen = r.FirstSeen, LastSeen = r.LastSeen,
        Seconds = r.Seconds, Sessions = r.Sessions, Servers = r.Servers.ToList(), ServerSeconds = new(r.ServerSeconds), Week = r.Week, WeekSeconds = r.WeekSeconds, Country = r.Country,
        LastServer = r.LastServer, VisitStart = r.VisitStart
    };

    private static string Clip(string? text, int max)
    {
        text = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length > max ? text[..max] : text;
    }

    public static bool IsSteamId(string value) =>
        // 17 digits, from the first real account (76561197960265728) up
        value.Length == 17 && value.StartsWith("7656119", StringComparison.Ordinal) && value.All(char.IsAsciiDigit)
        && string.CompareOrdinal(value, "76561197960265728") >= 0;

    // The panel stopping: everyone on is signed off and each server's map ends now, so the time played until then counts, and
    // it's all saved. Once only; statuses that come after are left out. Back within Away, the visits and maps go on with the
    // next start (GoOnFromBefore)
    internal void Stop()
    {
        Moment now = Now();
        lock (_lock)
        {
            if (_stopped)
                return;
            _stopped = true;
            foreach (string server in _online.Keys.Concat(_mapNow.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                Gone(server, Until(server, now), now);
        }
        try
        {
            Save();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _logger.LogWarning("History couldn't be saved as the panel stopped: {Error}", error.Message);
        }
    }

    // Stops the timer, then ends what's running and writes the players changed since the last save (Stop, if the host's
    // stopping didn't already)
    public void Dispose()
    {
        _timer.Dispose();
        Stop();
    }
}
