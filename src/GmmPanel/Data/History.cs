using System.Collections.Concurrent;
using System.Text.Json;
using GmmPanel.Protocol;

namespace GmmPanel.Data;

// What the panel remembers about the servers, in data/history: player counts (a sample every 5 minutes, for the graphs),
// every player seen (names, first and last seen, play time: from each status's roster) and the chat log (as the agent sends
// it). Plain files, no database: counts-<yyyy-MM>.csv and chat/<yyyy-MM-dd>.jsonl per server, players.json for all.
// How long chat, counts and players are kept is the Panel page's Retention (panel.json); Prune applies it.
// The lock guards only what's in memory. Files are written once it's let go, one writer at a time, and read without it,
// beside the writer (Lines), so a page reading a month of chat never holds up an agent's status, nor the other way round.
public sealed class History : IDisposable
{
    private readonly PanelStore _store;
    public int ChatDays => _store.Current.Retention.ChatDays;
    private static readonly TimeSpan SampleEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PlacesEvery = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _root;
    private readonly ILogger<History> _logger;
    private readonly object _lock = new();    // Players, who's on, samples, the maps playing now
    private readonly object _write = new();   // Appends and the map log's trim, one at a time
    private readonly object _save = new();    // players.json, one save at a time, so an older snapshot never lands after a newer one
    private readonly Dictionary<string, PlayerRecord> _players;
    private readonly Dictionary<string, Dictionary<string, DateTimeOffset>> _online = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _sampledAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;
    private bool _dirty;

    public History(PanelStore store, ILogger<History> logger)
    {
        _store = store;
        _root = Path.Combine(store.DataDirectory, "history");
        _logger = logger;
        Directory.CreateDirectory(_root);
        _players = Load();
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));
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
            if (!_sampledAt.TryGetValue(server, out DateTimeOffset last) || now - last >= SampleEvery)
            {
                _sampledAt[server] = now;
                sample = true;
            }
            ended = TrackMap(server, status, now);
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
                }
                foreach (string gone in online.Keys.Where(id => !here.ContainsKey(id)).ToList())
                    End(server, gone, now);
                _dirty = true;
            }
        }
        // The files once the lock is free
        if (sample)
            Append(Path.Combine(ServerDir(server), $"counts-{now:yyyy-MM}.csv"), $"{now.ToUnixTimeSeconds()},{status.Players},{status.MaxPlayers}\n");
        if (ended != null)
            WriteMap(server, ended);
    }

    // ---------- Recent maps: each map a server played, how long and its busiest moment (maps.jsonl per server) ----------

    public sealed record MapPlay(string Map, string Label, string Mode, DateTimeOffset Start, DateTimeOffset? End, int Peak);
    private readonly Dictionary<string, MapPlay> _mapNow = new(StringComparer.OrdinalIgnoreCase);
    private const int KeepMaps = 200;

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

    private void WriteMap(string server, MapPlay play)
    {
        string file = Path.Combine(ServerDir(server), "maps.jsonl");
        lock (_write)
        {
            Append(file, JsonSerializer.Serialize(play, Json) + "\n");
            // Kept short: the newest KeepMaps, swapped in whole so a reader never sees it half written
            try
            {
                string[] lines = File.ReadAllLines(file);
                if (lines.Length > KeepMaps * 2)
                    JsonFile.Write(file, System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines[^KeepMaps..]) + "\n"));
            }
            catch (IOException) { }
        }
    }

    // The newest first: the one playing now (no End), then the last ones played
    public List<MapPlay> RecentMaps(string server, int count)
    {
        var list = new List<MapPlay>();
        lock (_lock)
            if (_mapNow.TryGetValue(server, out MapPlay? now))
                list.Add(now);
        try
        {
            foreach (string line in Lines(Path.Combine(ServerDir(server), "maps.jsonl")).Reverse().Take(count))
                if (Parse<MapPlay>(line) is { } play)
                    list.Add(play);
        }
        catch (IOException) { }
        return list.Take(count).ToList();
    }

    // Stats' Maps board: every map in the servers' recent map logs (the newest ~200 plays each, and the ones playing now),
    // with its time played, how many times, its busiest moment and when it last ran
    public sealed record MapTotal(string Map, string Label, long Seconds, int Plays, int Peak, DateTimeOffset Last);

    public List<MapTotal> MapTotals()
    {
        var plays = new List<MapPlay>();
        foreach (string server in Servers())
            plays.AddRange(RecentMaps(server, KeepMaps * 2));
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
        return servers.SelectMany(server => RecentMaps(server, KeepMaps * 2))
            .Where(p => p.Peak > 0 && (p.End ?? now) > since)
            .GroupBy(p => p.Map, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MapTotal(g.Key, g.First().Label, (long)g.Sum(p => ((p.End ?? now) - (p.Start > since ? p.Start : since)).TotalSeconds), g.Count(), g.Max(p => p.Peak), g.Max(p => p.End ?? now)))
            .OrderByDescending(m => m.Seconds).ThenBy(m => m.Map, StringComparer.OrdinalIgnoreCase).Take(count).ToList();
    }

    public void OnOffline(string server)
    {
        lock (_lock)
        {
            if (_online.TryGetValue(server, out var online))
                foreach (string steamId in online.Keys.ToList())
                    End(server, steamId, DateTimeOffset.UtcNow);
            _dirty = true;
        }
    }

    public void OnChat(string server, ChatMessage message)
    {
        if (!IsSteamId(message.SteamId) || message.Text.Length == 0)
            return;
        var line = new ChatLine(message.At == default ? DateTimeOffset.UtcNow : message.At, message.SteamId, Clip(message.Name, 64), Clip(message.Team, 12), Clip(message.Text, 256), message.TeamOnly);
        Append(Path.Combine(ServerDir(server), "chat", $"{line.At:yyyy-MM-dd}.jsonl"), JsonSerializer.Serialize(line, Json) + "\n");
    }

    // ---------- For the pages ----------

    // Samples since a time, oldest first
    public List<(DateTimeOffset At, int Players, int Max)> Counts(string server, DateTimeOffset since)
    {
        var result = new List<(DateTimeOffset, int, int)>();
        for (DateTimeOffset month = new(since.Year, since.Month, 1, 0, 0, 0, TimeSpan.Zero); month <= DateTimeOffset.UtcNow; month = month.AddMonths(1))
        {
            foreach (string line in Lines(Path.Combine(ServerDir(server), $"counts-{month:yyyy-MM}.csv")))
            {
                string[] parts = line.Split(',');
                if (parts.Length >= 3 && long.TryParse(parts[0], out long unix) && int.TryParse(parts[1], out int players) && int.TryParse(parts[2], out int max))
                {
                    DateTimeOffset at = DateTimeOffset.FromUnixTimeSeconds(unix);
                    if (at >= since)
                        result.Add((at, players, max));
                }
            }
        }
        return result;
    }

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

    // Everyone seen, newest first, by name (any they've used) or SteamID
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

    // Each player's place on both boards, for profiles: worked out at most once a minute (PlacesEvery), not a whole board per
    // look. Who's left off counts as it was then, and the player asked about as they are now, so a profile hidden since has none
    private sealed record Places(DateTimeOffset At, Func<string, bool> LeftOff, Dictionary<string, int> Total, Dictionary<string, int> Week);
    private readonly object _placesLock = new();
    private Places? _places;

    // A player's place on a board (their profiles), or null when they're not on it
    public int? Place(string steamId, bool week, Func<string, bool> leftOff)
    {
        if (leftOff(steamId))
            return null;
        Places places;
        lock (_placesLock)
        {
            // Delegates are equal when they're the same method on the same object (UserPrefs.IsHidden)
            if (_places is not { } known || DateTimeOffset.UtcNow - known.At >= PlacesEvery || !known.LeftOff.Equals(leftOff))
                _places = WorkOutPlaces(leftOff);
            places = _places;
        }
        return (week ? places.Week : places.Total).TryGetValue(steamId, out int place) ? place : null;
    }

    // As Board orders them (most first; a tie keeps the players' order), from a copy taken under the lock
    private Places WorkOutPlaces(Func<string, bool> leftOff)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Time[] times;
        lock (_lock)
        {
            var running = Running();
            times = _players.Values.Select(p => Time.Of(p, running.GetValueOrDefault(p.SteamId))).ToArray();
        }
        var shown = times.Where(t => !leftOff(t.SteamId)).ToList();
        Dictionary<string, int> Ranked(bool week) => shown.Select(t => (t.SteamId, Value: t.Played(week, now))).Where(x => x.Value > 0)
            .OrderByDescending(x => x.Value).Select((x, i) => (x.SteamId, Place: i + 1)).ToDictionary(x => x.SteamId, x => x.Place);
        return new Places(now, leftOff, Ranked(false), Ranked(true));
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

    // The chat log, newest first: one server or all, a SteamID or a text search. Read a day at a time from the newest
    // (one file per server per day): once the page is full, the older days are only counted, by their lines (kept per
    // file until it changes), not read line by line, so a page stays quick however much chat the servers keep. A search
    // or a SteamID still reads every day, as only the lines can say what matches. Nothing here takes the lock.
    private readonly ConcurrentDictionary<string, (long Length, DateTime Written, int Lines)> _chatCounts = new();

    public (List<ChatLine> Rows, int Total) Chat(string? server, string? steamId, string search, int page, int pageSize, Func<string, bool>? allow = null, DateTimeOffset? since = null)
    {
        var found = new List<ChatLine>();
        int total = 0, needed = page * pageSize;
        bool everyLine = steamId != null || search.Length > 0;
        IEnumerable<string> servers = server != null ? new[] { server } : Servers();
        if (allow != null)
            servers = servers.Where(allow);
        // Every server's day files, grouped by day, newest day first (the file's name is its UTC date)
        var days = servers.SelectMany(name => Directory.Exists(Path.Combine(ServerDir(name), "chat"))
                ? Directory.GetFiles(Path.Combine(ServerDir(name), "chat"), "*.jsonl").Select(file => (Server: name, File: file, Day: Path.GetFileNameWithoutExtension(file)))
                : Enumerable.Empty<(string Server, string File, string Day)>())
            .GroupBy(f => f.Day).OrderByDescending(g => g.Key, StringComparer.Ordinal);
        string? firstDay = since?.UtcDateTime.ToString("yyyy-MM-dd");
        foreach (var day in days)
        {
            // A time range skips the days before it; its first day is read line by line (part of it is in range)
            if (firstDay != null && string.CompareOrdinal(day.Key, firstDay) < 0)
                break;
            bool whole = firstDay == null || string.CompareOrdinal(day.Key, firstDay) > 0;
            if (!everyLine && whole && found.Count >= needed)
            {
                total += day.Sum(f => LineCount(f.File));
                continue;
            }
            // A day is kept whole when the page still needs lines: its file runs oldest first, so stopping part way would
            // keep the day's oldest lines, not its newest
            bool keep = everyLine || found.Count < needed;
            foreach (var (name, file, _) in day)
                foreach (string text in Lines(file))
                {
                    if (Parse<ChatLine>(text) is not { } line || (steamId != null && line.SteamId != steamId) || (since != null && line.At < since))
                        continue;
                    if (search.Length > 0 && !line.Text.Contains(search, StringComparison.OrdinalIgnoreCase) && !line.Name.Contains(search, StringComparison.OrdinalIgnoreCase) && line.SteamId != search)
                        continue;
                    total++;
                    if (keep)
                        found.Add(line with { Server = name });
                }
        }
        found = found.OrderByDescending(l => l.At).ToList();
        return (found.Skip((page - 1) * pageSize).Take(pageSize).ToList(), total);
    }

    // A chat file's lines, counted once until it changes (today's file grows; older days don't)
    private int LineCount(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists)
            return 0;
        if (_chatCounts.TryGetValue(file, out var known) && known.Length == info.Length && known.Written == info.LastWriteTimeUtc)
            return known.Lines;
        int lines = Lines(file).Count(text => text.Length > 0);
        _chatCounts[file] = (info.Length, info.LastWriteTimeUtc, lines);
        return lines;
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
        }
    }

    private void Tick()
    {
        try
        {
            Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("History couldn't be saved: {Error}", error.Message);
        }
        try
        {
            Prune();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _logger.LogWarning("History couldn't be cleaned up: {Error}", error.Message);
        }
    }

    // players.json: a snapshot taken under the lock, written once it's let go (and tried again next time if it can't be)
    internal void Save()
    {
        lock (_save)
        {
            byte[] json;
            lock (_lock)
            {
                if (!_dirty)
                    return;
                json = JsonSerializer.SerializeToUtf8Bytes(_players.Values, Json);
                _dirty = false;
            }
            try
            {
                JsonFile.Write(Path.Combine(_root, "players.json"), json);
            }
            catch
            {
                lock (_lock)
                    _dirty = true;
                throw;
            }
        }
    }

    // What the Retention settings say has had its time: chat and count files by date, players by when they were last seen.
    // 0 keeps it all. Only past days and months go, never the files being written to.
    private void Prune()
    {
        Retention keep = _store.Current.Retention;
        DateTime chatCut = keep.ChatDays > 0 ? DateTime.UtcNow.AddDays(-keep.ChatDays) : DateTime.MinValue;
        DateTime countCut = keep.CountDays > 0 ? DateTime.UtcNow.AddDays(-keep.CountDays) : DateTime.MinValue;
        if (keep.PlayerDays > 0)
        {
            DateTimeOffset playerCut = DateTimeOffset.UtcNow.AddDays(-keep.PlayerDays);
            lock (_lock)
            {
                var gone = _players.Values.Where(p => p.LastSeen < playerCut).Select(p => p.SteamId).ToList();
                foreach (string id in gone)
                    _players.Remove(id);
                if (gone.Count > 0)
                    _dirty = true;
            }
        }
        foreach (string dir in Directory.GetDirectories(_root))
        {
            string chat = Path.Combine(dir, "chat");
            if (Directory.Exists(chat))
                foreach (string file in Directory.GetFiles(chat, "*.jsonl"))
                    if (DateTime.TryParse(Path.GetFileNameWithoutExtension(file), out DateTime day) && day < chatCut.Date)
                    {
                        File.Delete(file);
                        _chatCounts.TryRemove(file, out _);
                    }
            foreach (string file in Directory.GetFiles(dir, "counts-*.csv"))
                if (DateTime.TryParse(Path.GetFileNameWithoutExtension(file)["counts-".Length..] + "-01", out DateTime month) && month.AddMonths(1) < countCut)
                    File.Delete(file);
        }
    }

    // A players.json that can't be read is set aside and a new one started (JsonFile); it never fails quietly into being saved over
    private Dictionary<string, PlayerRecord> Load()
    {
        var players = new Dictionary<string, PlayerRecord>();
        foreach (PlayerRecord? player in JsonFile.Load<List<PlayerRecord?>>(Path.Combine(_root, "players.json"), Json, _logger))
            if (player != null && IsSteamId(player.SteamId))
                players[player.SteamId] = player;
        return players;
    }

    // A server's folder ("_" for a name that can't be one); the first write makes it
    private string ServerDir(string server) => Path.Combine(_root, PanelStore.IsServerName(server) ? server : "_");

    // The servers with a folder here
    private IEnumerable<string> Servers() =>
        Directory.Exists(_root) ? Directory.GetDirectories(_root).Select(d => Path.GetFileName(d)) : Array.Empty<string>();

    // One writer at a time, so two never meet in a file; readers open it beside them (Lines)
    private void Append(string file, string text)
    {
        try
        {
            lock (_write)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.AppendAllText(file, text);
            }
        }
        catch (IOException error)
        {
            _logger.LogWarning("History couldn't write {File}: {Error}", Path.GetFileName(file), error.Message);
        }
    }

    // A history file's lines, read beside its writer: appends and a swapped-in trim go on while it's open, and a file that's
    // gone (pruned) reads as empty. The last line may be half written, so callers skip what doesn't parse
    private static IEnumerable<string> Lines(string file)
    {
        FileStream? stream;
        try
        {
            stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            stream = null;
        }
        if (stream == null)
            yield break;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
            yield return line;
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

    public void Dispose()
    {
        _timer.Dispose();
        Tick();
    }
}
