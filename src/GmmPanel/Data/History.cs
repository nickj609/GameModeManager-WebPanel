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
// and only the players marked are written, every 2 minutes and when the panel stops. Chat, counts and maps are written as
// they come and read with SQL. The lock guards only what's in memory; the database is read and written once it's let go,
// so a page reading a month of chat never holds up an agent's status, nor the other way round.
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
    private readonly object _lock = new();    // Players, who's on, samples, the maps playing now
    private readonly object _save = new();    // Players written (or forgotten) one batch at a time, so an older copy never lands after a newer one
    private readonly Dictionary<string, PlayerRecord> _players;
    private readonly HashSet<string> _changed = new();   // Players changed since they were last written
    private readonly Dictionary<string, Dictionary<string, DateTimeOffset>> _online = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _sampledAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;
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
        DaysSchema
    };

    private const string PlayerColumns = "steamid, name, names, first_seen, last_seen, seconds, sessions, servers, server_seconds, week, week_seconds, country";
    private const string WritePlayerSql = $"INSERT OR REPLACE INTO history_players ({PlayerColumns}) VALUES (@steamid, @name, @names, @first, @last, @seconds, @sessions, @servers, @serverSeconds, @week, @weekSeconds, @country)";
    private const string AddCountSql = "INSERT OR REPLACE INTO history_counts (server, at, players, max_players) VALUES (@server, @at, @players, @max)";
    private const string AddChatSql = "INSERT INTO history_chat (server, at, steamid, name, team, text, team_only, find) VALUES (@server, @at, @steamid, @name, @team, @text, @teamOnly, @find)";
    private const string AddMapSql = "INSERT INTO history_maps (server, map, label, mode, started, ended, peak) VALUES (@server, @map, @label, @mode, @started, @ended, @peak)";

    // lifetime: the panel stopping (an update, a restart) ends the sessions and maps running then, as the host begins to stop,
    // before the links close and while there's still time to write them (Docker stops a container after 10 seconds)
    public History(PanelStore store, ILogger<History> logger, IHostApplicationLifetime? lifetime = null)
    {
        _store = store;
        _logger = logger;
        store.Db.Ensure(Store, Schema);
        store.Db.Import(Store, Store, Import);
        _players = Load();
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));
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
        public long Seconds { get; set; }                       // Finished sessions only; add the running one with Online
        public int Sessions { get; set; }
        public List<string> Servers { get; set; } = new();
        public Dictionary<string, long> ServerSeconds { get; set; } = new();   // Finished sessions per server (counted since the panel began keeping them), for "Plays on"
        public string Week { get; set; } = "";              // The ISO week WeekSeconds counts (2026-W46)
        public long WeekSeconds { get; set; }               // Finished sessions this week
        public string Country { get; set; } = "";           // The last country the agent looked up (ISO alpha-2), for "Player countries"
    }

    public sealed record ChatLine(DateTimeOffset At, string SteamId, string Name, string Team, string Text, bool TeamOnly, string Server = "");

    // ---------- From the agents ----------

    public void OnStatus(string server, StatusSnapshot status)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool sample = false;
        MapPlay? ended;
        lock (_lock)
        {
            if (_stopped)
                return;   // Stopping: what Stop ended stays ended
            if (!_sampledAt.TryGetValue(server, out DateTimeOffset last) || now - last >= SampleEvery)
            {
                _sampledAt[server] = now;
                sample = true;
            }
            MapPlay? before = _mapNow.GetValueOrDefault(server);
            ended = TrackMap(server, status, now);
            MapStarted(server, before, now);
            if (status.Roster != null)
            {
                if (!_online.TryGetValue(server, out var online))
                    _online[server] = online = new();
                var here = status.Roster.Where(p => IsSteamId(p.SteamId)).GroupBy(p => p.SteamId).ToDictionary(g => g.Key, g => g.First());
                foreach (var (steamId, entry) in here)
                {
                    PlayerRecord record = Record(steamId, now);
                    if (!online.ContainsKey(steamId))
                    {
                        online[steamId] = now;
                        record.Sessions++;
                    }
                    record.LastSeen = now;
                    Rename(record, entry.Name);
                    if (entry.Country is { Length: 2 } country && country.All(char.IsAsciiLetter))
                        record.Country = country.ToUpperInvariant();
                    if (!record.Servers.Contains(server, StringComparer.OrdinalIgnoreCase))
                        record.Servers.Add(server);
                    _changed.Add(steamId);
                }
                foreach (string gone in online.Keys.Where(id => !here.ContainsKey(id)).ToList())
                    End(server, gone, now);
            }
        }
        // The database once the lock is free: the sample and the map that ended, together
        if (sample || ended != null)
            Write(server, (c, t) =>
            {
                if (sample)
                    RunOnce(c, t, AddCountSql, server, now.ToUnixTimeMilliseconds(), status.Players, status.MaxPlayers);
                if (ended != null)
                    AddMap(c, t, server, ended);
            });
        WriteDays();
    }

    // ---------- Recent maps: each map a server played, how long and its busiest moment ----------

    public sealed record MapPlay(string Map, string Label, string Mode, DateTimeOffset Start, DateTimeOffset? End, int Peak);
    private readonly Dictionary<string, MapPlay> _mapNow = new(StringComparer.OrdinalIgnoreCase);
    private const int KeepMaps = 400;   // Each server's newest plays; older ones go as new ones come

    // Called under _lock: the map changed (the one before is returned, to be written down once the lock is free), or the
    // current one's peak rose
    private MapPlay? TrackMap(string server, StatusSnapshot status, DateTimeOffset now)
    {
        string map = status.Map.Name;
        if (string.IsNullOrEmpty(map))
            return null;
        if (_mapNow.TryGetValue(server, out MapPlay? current) && current.Map.Equals(map, StringComparison.OrdinalIgnoreCase))
        {
            if (status.Players > current.Peak)
                _mapNow[server] = current with { Peak = status.Players };
            return null;
        }
        _mapNow[server] = new MapPlay(map, status.Map.Label, status.Mode.Label, now, null, status.Players);
        return current == null ? null : current with { End = now };
    }

    // A play into the map log, which is kept short: the server's newest KeepMaps
    private static void AddMap(SqliteConnection c, SqliteTransaction t, string server, MapPlay play)
    {
        RunOnce(c, t, AddMapSql, server, play.Map, play.Label, play.Mode, play.Start.ToUnixTimeMilliseconds(), play.End?.ToUnixTimeMilliseconds(), play.Peak);
        TrimMaps(c, t, server);
    }

    private static void TrimMaps(SqliteConnection c, SqliteTransaction t, string server) => PanelDb.Execute(c, t,
        "DELETE FROM history_maps WHERE server = @server AND id < (SELECT MIN(id) FROM (SELECT id FROM history_maps WHERE server = @server ORDER BY id DESC LIMIT @keep))",
        ("@server", server), ("@keep", KeepMaps));

    // The newest first: the one playing now (no End), then the last ones played
    public List<MapPlay> RecentMaps(string server, int count)
    {
        var list = new List<MapPlay>();
        lock (_lock)
            if (_mapNow.TryGetValue(server, out MapPlay? now))
                list.Add(now);
        list.AddRange(_store.Db.Read(c => Maps(c, "WHERE server = @server ORDER BY id DESC LIMIT @count", ("@server", server), ("@count", count))));
        return list.Take(count).ToList();
    }

    // Stats' Maps board: every map in the servers' map logs (the newest KeepMaps plays each, and the ones playing now), with
    // its time played, how many times, its busiest moment and when it last ran
    public sealed record MapTotal(string Map, string Label, long Seconds, int Plays, int Peak, DateTimeOffset Last);

    public List<MapTotal> MapTotals()
    {
        List<MapPlay> plays;
        lock (_lock)
            plays = _mapNow.Values.ToList();
        plays.AddRange(_store.Db.Read(c => Maps(c, "ORDER BY id DESC")));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return plays.GroupBy(p => p.Map, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MapTotal(g.Key, g.First().Label, (long)g.Sum(p => ((p.End ?? now) - p.Start).TotalSeconds), g.Count(), g.Max(p => p.Peak), g.Max(p => p.End ?? now)))
            .ToList();
    }

    // The Servers page: the maps these servers played most since a time. Only plays someone was there for, so an empty
    // server's map doesn't win by standing still
    public List<MapTotal> TopMaps(IEnumerable<string> servers, DateTimeOffset since, int count)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return servers.SelectMany(server => RecentMaps(server, KeepMaps))
            .Where(p => p.Peak > 0 && (p.End ?? now) > since)
            .GroupBy(p => p.Map, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MapTotal(g.Key, g.First().Label, (long)g.Sum(p => ((p.End ?? now) - (p.Start > since ? p.Start : since)).TotalSeconds), g.Count(), g.Max(p => p.Peak), g.Max(p => p.End ?? now)))
            .OrderByDescending(m => m.Seconds).ThenBy(m => m.Map, StringComparer.OrdinalIgnoreCase).Take(count).ToList();
    }

    private static List<MapPlay> Maps(SqliteConnection c, string rest, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = PanelDb.Command(c, null, "SELECT map, label, mode, started, ended, peak FROM history_maps " + rest, parameters);
        using SqliteDataReader row = command.ExecuteReader();
        var plays = new List<MapPlay>();
        while (row.Read())
            plays.Add(new MapPlay(row.GetString(0), row.GetString(1), row.GetString(2), At(row.GetInt64(3)), row.IsDBNull(4) ? null : At(row.GetInt64(4)), row.GetInt32(5)));
        return plays;
    }

    public void OnOffline(string server)
    {
        lock (_lock)
        {
            if (_online.TryGetValue(server, out var online))
                foreach (string steamId in online.Keys.ToList())
                    End(server, steamId, DateTimeOffset.UtcNow);
        }
        WriteDays();
    }

    public void OnChat(string server, ChatMessage message)
    {
        if (!IsSteamId(message.SteamId) || message.Text.Length == 0)
            return;
        DateTimeOffset at = message.At == default ? DateTimeOffset.UtcNow : message.At;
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

    public PlayerRecord? Player(string steamId)
    {
        lock (_lock)
            return _players.TryGetValue(steamId, out PlayerRecord? record) ? Copy(record) : null;
    }

    // When this player's current session started, on any server (null: not on now)
    public (string Server, DateTimeOffset Since)? OnlineNow(string steamId)
    {
        lock (_lock)
        {
            foreach (var (server, online) in _online)
                if (online.TryGetValue(steamId, out DateTimeOffset since))
                    return (server, since);
            return null;
        }
    }

    public Dictionary<string, DateTimeOffset> OnlineOn(string server)
    {
        lock (_lock)
            return _online.TryGetValue(server, out var online) ? new(online) : new();
    }

    public static string WeekOf(DateTimeOffset at) => $"{System.Globalization.ISOWeek.GetYear(at.UtcDateTime)}-W{System.Globalization.ISOWeek.GetWeekOfYear(at.UtcDateTime):D2}";

    private static DateTimeOffset StartOfWeek(DateTimeOffset at)
    {
        DateTime day = at.UtcDateTime.Date;
        int back = ((int)day.DayOfWeek + 6) % 7;   // Monday
        return new DateTimeOffset(day.AddDays(-back), TimeSpan.Zero);
    }

    // What play time needs of a player: their finished sessions and when the running one began (null: not on)
    private readonly record struct Time(string SteamId, long Seconds, string Week, long WeekSeconds, DateTimeOffset? Since)
    {
        public static Time Of(PlayerRecord record, DateTimeOffset? since) => new(record.SteamId, record.Seconds, record.Week, record.WeekSeconds, since);

        // All time, or this week (from Monday), the running session included
        public long Played(bool week, DateTimeOffset now)
        {
            if (!week)
                return Seconds + (Since is { } on ? (long)(now - on).TotalSeconds : 0);
            DateTimeOffset monday = StartOfWeek(now);
            return (Week == WeekOf(now) ? WeekSeconds : 0) + (Since is { } start ? (long)(now - (start > monday ? start : monday)).TotalSeconds : 0);
        }
    }

    // Called under _lock: when each player who's on began (the first server they're on, as OnlineNow)
    private Dictionary<string, DateTimeOffset?> Running()
    {
        var running = new Dictionary<string, DateTimeOffset?>();
        foreach (var online in _online.Values)
            foreach (var (steamId, since) in online)
                running.TryAdd(steamId, since);
        return running;
    }

    // Play time this week, the running session included
    public long WeekSeconds(PlayerRecord record) => Time.Of(record, OnlineNow(record.SteamId)?.Since).Played(true, DateTimeOffset.UtcNow);

    // The week's most played, and the people seen for the first time since a time (newest first)
    // hidden: people whose profile is hidden; they're counted but never named
    public List<(PlayerRecord Player, long Seconds)> TopThisWeek(int count, Func<string, bool> hidden)
    {
        List<PlayerRecord> all;
        lock (_lock)
            all = _players.Values.Where(p => p.LastSeen >= StartOfWeek(DateTimeOffset.UtcNow) && !hidden(p.SteamId)).Select(Copy).ToList();
        return all.Select(p => (p, WeekSeconds(p))).Where(x => x.Item2 > 0).OrderByDescending(x => x.Item2).Take(count).ToList();
    }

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

    // Where a player plays most (their public profile): every server they've been on, the most hours first, the running session included
    public List<(string Server, long Seconds)> ServersByTime(PlayerRecord record)
    {
        var now = OnlineNow(record.SteamId);
        return record.Servers.Select(s => (s, record.ServerSeconds.GetValueOrDefault(s)
                + (now is { } on && on.Server.Equals(s, StringComparison.OrdinalIgnoreCase) ? (long)(DateTimeOffset.UtcNow - on.Since).TotalSeconds : 0)))
            .OrderByDescending(x => x.Item2).ToList();
    }

    // Total play time, the running session included
    public long Seconds(PlayerRecord record) => Time.Of(record, OnlineNow(record.SteamId)?.Since).Played(false, DateTimeOffset.UtcNow);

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
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<(PlayerRecord Player, long Value)> rows;
        lock (_lock)
        {
            var running = Running();
            rows = _players.Values.Select(p => (Player: p, Value: Time.Of(p, running.GetValueOrDefault(p.SteamId)).Played(week, now)))
                .Where(x => x.Value > 0).Select(x => (Player: Copy(x.Player), x.Value)).ToList();
        }
        return rows.Where(x => !leftOff(x.Player.SteamId)).OrderByDescending(x => x.Value).ToList();
    }

    // The boards (all time, this week, newest) and each player's place on them, for Stats and profiles: worked out at most
    // once a minute (PlacesEvery) and shared by every look, not a whole board sorted and copied per page. Who's left off
    // counts as it was then; the players asked about are checked as they are now, so a profile hidden since isn't shown
    public sealed record BoardEntry(string SteamId, long Value, string[] Names, DateTimeOffset FirstSeen);
    private sealed record Boards(DateTimeOffset At, Func<string, bool> LeftOff, BoardEntry[] Total, BoardEntry[] Week, BoardEntry[] Newest,
        Dictionary<string, int> TotalPlaces, Dictionary<string, int> WeekPlaces);
    private readonly object _placesLock = new();
    private Boards? _boards;

    private Boards Ranked(Func<string, bool> leftOff)
    {
        lock (_placesLock)
        {
            // Delegates are equal when they're the same method on the same object (UserPrefs.IsHidden)
            if (_boards is not { } known || DateTimeOffset.UtcNow - known.At >= PlacesEvery || !known.LeftOff.Equals(leftOff))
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
    // (kept when searching by name or SteamID), and how many match. Only the page's players are copied
    public (List<(PlayerRecord Player, long Value, int Place)> Rows, int Total)? BoardPage(string board, string search, int page, int pageSize, Func<string, bool> leftOff)
    {
        Boards boards = Ranked(leftOff);
        BoardEntry[]? list = board switch { "played" => boards.Total, "week" => boards.Week, "newest" => boards.Newest, _ => null };
        if (list == null)
            return null;
        var matches = list.Select((entry, i) => (Entry: entry, Place: i + 1))
            .Where(x => (search.Length == 0 || x.Entry.SteamId == search || x.Entry.Names.Any(n => n.Contains(search, StringComparison.OrdinalIgnoreCase)))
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
    // times, names and first sighting, no full copies
    private Boards WorkOutBoards(Func<string, bool> leftOff)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        (Time Time, string[] Names, DateTimeOffset FirstSeen)[] players;
        lock (_lock)
        {
            var running = Running();
            players = _players.Values.Select(p => (Time.Of(p, running.GetValueOrDefault(p.SteamId)), p.Names.Count > 0 ? p.Names.ToArray() : new[] { p.Name }, p.FirstSeen)).ToArray();
        }
        var shown = players.Where(p => !leftOff(p.Time.SteamId)).ToList();
        BoardEntry[] Board(bool week) => shown.Select(p => new BoardEntry(p.Time.SteamId, p.Time.Played(week, now), p.Names, p.FirstSeen)).Where(x => x.Value > 0)
            .OrderByDescending(x => x.Value).ToArray();
        static Dictionary<string, int> Places(BoardEntry[] board) => board.Select((x, i) => (x.SteamId, Place: i + 1)).ToDictionary(x => x.SteamId, x => x.Place);
        BoardEntry[] total = Board(false), week = Board(true);
        BoardEntry[] newest = shown.OrderByDescending(p => p.FirstSeen).Select(p => new BoardEntry(p.Time.SteamId, 0, p.Names, p.FirstSeen)).ToArray();
        return new Boards(now, leftOff, total, week, newest, Places(total), Places(week));
    }

    // allow: the servers the viewer may see (null: all); a player shows when seen on one of them
    public (List<PlayerRecord> Rows, int Total) Players(string search, int page, int pageSize, Func<string, bool>? allow = null, string sort = "", string onlyServer = "")
    {
        lock (_lock)
        {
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
                "played" => (desc ? rows.OrderByDescending(p => Seconds(p)) : rows.OrderBy(p => Seconds(p))).ToList(),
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
        return (rows, ChatCount(c, filters, search));
    });

    // The same newest first by Keyset (Moderate's chat log): the first page, or on from a line toward older or newer ones, so a
    // deep page reads only its own lines from each server, however far back it is. The count is as Chat's
    public (KeysetPage<ChatLine> Page, int Total) ChatPage(string? steamId, string search, int pageSize, Func<string, bool>? allow = null, DateTimeOffset? since = null,
        Keyset? older = null, Keyset? newer = null) => _store.Db.Read(c =>
    {
        var filters = ChatFilters(c, null, steamId, search, allow, since);
        KeysetPage<ChatLine> page = KeysetPage<ChatLine>.Read((from, towardOlder, take) => ChatRead(c, filters, from, towardOlder, take)
            .Select(f => (f.Key, f.Line)).ToList(), newestFirst: true, pageSize, older, newer);
        return (page, ChatCount(c, filters, search));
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

    private void End(string server, string steamId, DateTimeOffset now)
    {
        if (!_online.TryGetValue(server, out var online) || !online.Remove(steamId, out DateTimeOffset since))
            return;
        Played(server, steamId, since, now);
        if (_players.TryGetValue(steamId, out PlayerRecord? record))
        {
            record.Seconds += (long)Math.Max(0, (now - since).TotalSeconds);
            record.ServerSeconds[server] = record.ServerSeconds.GetValueOrDefault(server) + (long)Math.Max(0, (now - since).TotalSeconds);
            string week = WeekOf(now);
            if (record.Week != week)
            {
                record.Week = week;
                record.WeekSeconds = 0;
            }
            record.WeekSeconds += (long)Math.Max(0, (now - (since > StartOfWeek(now) ? since : StartOfWeek(now))).TotalSeconds);
            record.LastSeen = now;
            _changed.Add(steamId);
        }
    }

    // An agent's status or chat, written as it comes. A database that can't take it is logged, never thrown at the agent's link
    private void Write(string server, Action<SqliteConnection, SqliteTransaction> work)
    {
        try
        {
            _store.Db.Write(work);
        }
        catch (SqliteException error)
        {
            _logger.LogWarning("History couldn't be written for {Server}: {Error}", server, error.Message);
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

    // The players changed since the last save, copied under the lock and written once it's let go, in one transaction (and
    // marked again, to be tried next time, if they can't be)
    internal void Save()
    {
        WriteDays();   // Time by day and map that couldn't be written as it came
        lock (_save)
        {
            List<PlayerRecord> changed;
            lock (_lock)
            {
                if (_changed.Count == 0)
                    return;
                changed = _changed.Where(_players.ContainsKey).Select(id => Copy(_players[id])).ToList();
                _changed.Clear();
            }
            try
            {
                _store.Db.Write((c, t) =>
                {
                    using SqliteCommand write = Statement(c, t, WritePlayerSql);
                    foreach (PlayerRecord player in changed)
                        WritePlayer(write, player);
                });
            }
            catch
            {
                lock (_lock)
                    foreach (PlayerRecord player in changed)
                        _changed.Add(player.SteamId);
                throw;
            }
        }
    }

    // What the Retention settings say has had its time: chat and counts by when they were written, players by when they were
    // last seen. 0 keeps it all. In chunks (PanelDb.DeleteInChunks), so a first cleanup of a year of chat doesn't hold up the
    // agents' statuses and sign-ins for its whole length
    internal void Prune()
    {
        Retention keep = _store.Current.Retention;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (keep.ChatDays > 0)
            _store.Db.DeleteInChunks("history_chat", "rowid", "at < @cut", ("@cut", now.AddDays(-keep.ChatDays).ToUnixTimeMilliseconds()));
        if (keep.CountDays > 0)
            _store.Db.DeleteInChunks("history_counts", "server, at", "at < @cut", ("@cut", now.AddDays(-keep.CountDays).ToUnixTimeMilliseconds()));
        if (keep.PlayerDays == 0)
            return;
        PruneDays(now.AddDays(-keep.PlayerDays));
        lock (_save)
        {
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
                _store.Db.Write((c, t) =>
                {
                    using SqliteCommand forget = Statement(c, t, "DELETE FROM history_players WHERE steamid = @steamid");
                    foreach (string id in chunk)
                        Run(forget, id);
                });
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
                ServerSeconds = FromJson<Dictionary<string, long>>(row.GetString(8)), Week = row.GetString(9), WeekSeconds = row.GetInt64(10), Country = row.GetString(11)
            };
        return players;
    });

    private static void WritePlayer(SqliteCommand write, PlayerRecord p) =>
        Run(write, p.SteamId, p.Name ?? "", JsonSerializer.Serialize(p.Names ?? new(), Json), p.FirstSeen.ToUnixTimeMilliseconds(), p.LastSeen.ToUnixTimeMilliseconds(),
            p.Seconds, p.Sessions, JsonSerializer.Serialize(p.Servers ?? new(), Json), JsonSerializer.Serialize(p.ServerSeconds ?? new(), Json), p.Week ?? "", p.WeekSeconds, p.Country ?? "");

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
                        Run(add, server, play.Map, play.Label ?? "", play.Mode ?? "", play.Start.ToUnixTimeMilliseconds(), play.End?.ToUnixTimeMilliseconds(), play.Peak);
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
        Seconds = r.Seconds, Sessions = r.Sessions, Servers = r.Servers.ToList(), ServerSeconds = new(r.ServerSeconds), Week = r.Week, WeekSeconds = r.WeekSeconds, Country = r.Country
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

    // The panel stopping: everyone on is signed off and each server's map ends now, so the time played until then counts
    // (a session or map still running when the panel stopped was lost before), then the players are saved. Once only;
    // statuses that come after are left out. The next start begins new sessions and maps for whoever is on then
    internal void Stop()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<(string Server, MapPlay Play)> ended;
        lock (_lock)
        {
            if (_stopped)
                return;
            _stopped = true;
            foreach (var (server, online) in _online)
                foreach (string steamId in online.Keys.ToList())
                    End(server, steamId, now);
            ended = _mapNow.Select(m => (m.Key, m.Value with { End = now })).ToList();
            _mapNow.Clear();
        }
        try
        {
            if (ended.Count > 0)
                _store.Db.Write((c, t) =>
                {
                    foreach (var (server, play) in ended)
                        AddMap(c, t, server, play);
                });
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
