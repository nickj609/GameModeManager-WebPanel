using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// Who's on each server, how long they've played, and the map each server plays. Time is measured on the panel's own running
// clock (TimeProvider's timestamps, as the time since the panel started), never as one date less another, so a machine whose
// clock is put right (a Raspberry Pi keeps none while it's off) gives nobody hours they didn't play, nor takes any.
// A visit's time goes into the player's record, their days and their maps together, by the same whole seconds, up to where
// Counted stands: at each save (every 2 minutes, the most a power cut can lose), as the server's map changes, and as they
// leave. What they've played since then is added as it's read (Rest). Time no status covers isn't counted.
public sealed partial class History
{
    // Nothing heard of a player or a server for this long and they're gone: time stops counting and whoever is seen next begins
    // a new visit. Back sooner, it's the same visit going on: a link that dropped, the panel updating, a game that crashed, a
    // map change that empties the server for a moment. The same goes for the map a server plays
    private static readonly TimeSpan Away = TimeSpan.FromMinutes(3);

    // Now: on the running clock and by the date, and the zone the panel's days and weeks are in
    private readonly record struct Moment(TimeSpan Clock, DateTimeOffset Utc, TimeZoneInfo Zone)
    {
        // When that was, by the clock on the wall now
        public DateTimeOffset At(TimeSpan clock) => Utc - (Clock - clock);
        public DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Zone).DateTime);
    }

    // Before the lock is taken: the zone comes from panel.json, which may be read again for it
    private Moment Now() => new(_time.GetElapsedTime(_began), _time.GetUtcNow(), _zone());

    private sealed class Visit
    {
        public required TimeSpan Started { get; init; }   // For "online for": before the panel's own start when the visit goes on from before a restart
        public required long Turn { get; init; }          // Counts up with each visit, so it's known which one came last
        public TimeSpan Counted { get; set; }             // Its time is in the record, the days and the maps up to here
    }

    // All under _lock
    private readonly Dictionary<string, Dictionary<string, Visit>> _online = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TimeSpan> _heard = new(StringComparer.OrdinalIgnoreCase);   // Each connected server's last status
    private readonly Dictionary<(string Server, string SteamId), (TimeSpan At, TimeSpan Started)> _left = new();   // Who left where within Away
    private long _turns;

    private static (string, string) LeftKey(string server, string steamId) => (server.ToLowerInvariant(), steamId);

    // Where a player is; on two servers at once, the one they came to last (the other hasn't noticed them leave yet)
    private (string Server, Visit Visit)? On(string steamId)
    {
        (string Server, Visit Visit)? on = null;
        foreach (var (server, online) in _online)
            if (online.TryGetValue(steamId, out Visit? visit) && (on == null || visit.Turn > on.Value.Visit.Turn))
                on = (server, visit);
        return on;
    }

    // How far a server's time counts: now, unless it went quiet
    private TimeSpan Until(string server, Moment now) =>
        _heard.TryGetValue(server, out TimeSpan heard) && heard + Away < now.Clock ? heard + Away : now.Clock;

    private void Arrive(string server, Dictionary<string, Visit> online, PlayerRecord record, Moment now)
    {
        // Nobody plays on two servers at once: the one they were on counts up to here, and no further while they're on this one
        if (On(record.SteamId) is { } other)
            Count(other.Server, record.SteamId, other.Visit, Until(other.Server, now), now);
        bool goesOn = _left.Remove(LeftKey(server, record.SteamId), out var left) && now.Clock - left.At <= Away;
        if (!goesOn)
            record.Sessions++;
        var visit = new Visit { Started = goesOn ? left.Started : now.Clock, Counted = now.Clock, Turn = ++_turns };
        online[record.SteamId] = visit;
        record.LastServer = server;
        record.VisitStart = now.At(visit.Started);
    }

    private void Leave(string server, string steamId, TimeSpan until, Moment now)
    {
        if (!_online.TryGetValue(server, out var online) || !online.TryGetValue(steamId, out Visit? visit))
            return;
        Count(server, steamId, visit, until, now);
        bool counting = On(steamId)?.Visit == visit;
        online.Remove(steamId);
        _left[LeftKey(server, steamId)] = (until, visit.Started);
        if (On(steamId) is { } other)
        {
            if (counting && other.Visit.Counted < now.Clock)
                other.Visit.Counted = now.Clock;   // Its time is theirs again, from here on
        }
        else if (_players.TryGetValue(steamId, out PlayerRecord? record))
        {
            record.LastSeen = now.At(until);
            _changed.Add(steamId);
        }
    }

    // A visit's time up to a moment, once: whole seconds, the rest of one waiting for the next time, so however often it's
    // counted it adds up to the same. Counted moves on in any case; the time is the player's only on the server they came to last
    private void Count(string server, string steamId, Visit visit, TimeSpan until, Moment now)
    {
        long seconds = (long)(until - visit.Counted).TotalSeconds;
        if (seconds <= 0)
            return;
        DateTimeOffset from = now.At(visit.Counted), to = from.AddSeconds(seconds);
        visit.Counted += TimeSpan.FromSeconds(seconds);
        if (On(steamId)?.Visit != visit || !_players.TryGetValue(steamId, out PlayerRecord? record))
            return;
        record.Seconds += seconds;
        record.ServerSeconds[server] = record.ServerSeconds.GetValueOrDefault(server) + seconds;
        // This week's: the same days as history_days adds up from Monday. A record already counting the week after (the clock or
        // the zone went back over a Monday) keeps that; any other week starts again
        DateOnly today = now.Day(to), monday = PanelTime.Monday(today);
        string week = PanelTime.WeekOf(today);
        if (record.Week != week && record.Week != PanelTime.WeekOf(today.AddDays(7)))
        {
            record.Week = week;
            record.WeekSeconds = 0;
        }
        foreach (var (day, part) in ByDay(from, to, now.Zone))
        {
            _played.Add((steamId, DayKey(day), server), part);
            if (day >= monday && record.Week == week)
                record.WeekSeconds += part;
        }
        if (_mapNow.TryGetValue(server, out Playing? map))
            _played.Add((steamId, map.Map), map.Label, seconds, to);
        _changed.Add(steamId);
    }

    // Everyone on a server up to now: before its map changes, and at each save
    private void CountAll(string server, Moment now)
    {
        TimeSpan until = Until(server, now);
        if (_online.TryGetValue(server, out var online))
            foreach (var (steamId, visit) in online)
                Count(server, steamId, visit, until, now);
    }

    // A server gone: its link ended, it went quiet, or the panel stops. Everyone on leaves, and its map ends
    private void Gone(string server, TimeSpan mapUntil, Moment now)
    {
        TimeSpan until = Until(server, now);
        if (_online.TryGetValue(server, out var online))
            foreach (string steamId in online.Keys.ToList())
                Leave(server, steamId, until, now);
        _heard.Remove(server);
        if (!_mapNow.Remove(server, out Playing? play))
            return;
        play.Count(mapUntil, false);   // Not while it's away, if it goes on
        _ended.Add((server, play, play.As(now, mapUntil)));
        _mapLeft[server] = (play, until);
    }

    // What someone on now has played since it was last counted: added to what's in their record or the tables as those are read
    private readonly record struct Rest(string Server, DateTimeOffset From, DateTimeOffset To)
    {
        public long Seconds => (long)(To - From).TotalSeconds;
        public long Since(DateTimeOffset at) => (long)Math.Max(0, (To - (From > at ? From : at)).TotalSeconds);
    }

    private Rest? RestOf(string steamId, Moment now)
    {
        if (On(steamId) is not { } on)
            return null;
        TimeSpan until = Until(on.Server, now);
        return until > on.Visit.Counted ? new Rest(on.Server, now.At(on.Visit.Counted), now.At(until)) : null;
    }

    private Dictionary<string, Rest?> Rests(Moment now) =>
        _online.Values.SelectMany(online => online.Keys).Distinct().ToDictionary(id => id, id => RestOf(id, now));

    // The visits and maps of just before the panel stopped (an update, a power cut) go on when they're back within Away
    private void GoOnFromBefore()
    {
        Moment now = Now();
        TimeSpan? Ago(DateTimeOffset at) => now.Utc - at is { } ago && ago >= TimeSpan.Zero && ago <= Away ? ago : null;
        foreach (PlayerRecord p in _players.Values)
            if (p.LastServer.Length > 0 && Ago(p.LastSeen) is { } seen)
                _left[LeftKey(p.LastServer, p.SteamId)] = (now.Clock - seen, now.Clock - (now.Utc - (p.VisitStart < p.LastSeen ? p.VisitStart : p.LastSeen)));
        foreach (var (id, server, play) in _store.Db.Read(c => Maps(c, "WHERE id IN (SELECT MAX(id) FROM history_maps GROUP BY server)")))
            if (play.End is { } end && Ago(end) is { } ended)
                _mapLeft[server] = (new Playing { Map = play.Map, Label = play.Label, Mode = play.Mode, Peak = play.Peak, Start = play.Start, Row = id,
                    Played = TimeSpan.FromSeconds(play.Seconds ?? 0), LastOn = play.LastOn is { } on ? now.Clock - (now.Utc - on) : null,
                    Started = now.Clock - (now.Utc - play.Start) }, now.Clock - ended);
    }

    // ---------- The map each server plays: how long, and its busiest moment ----------

    // Seconds: how long someone was on, of the time it ran, and LastOn: when someone last was (null: nobody was, or from before
    // that was kept, see CountOlderPlays)
    public sealed record MapPlay(string Map, string Label, string Mode, DateTimeOffset Start, DateTimeOffset? End, int Peak, long? Seconds = null, DateTimeOffset? LastOn = null);

    // A play in the map log has its row from when it starts, brought up to date at each save and as it ends, so a power cut
    // loses its last 2 minutes at most
    private sealed class Playing
    {
        public required string Map { get; init; }
        public required string Label { get; init; }
        public required string Mode { get; set; }
        public required TimeSpan Started { get; init; }
        public DateTimeOffset Start { get; set; }   // Started as a date, as its row has it
        public int Peak { get; set; }
        public TimeSpan Played { get; set; }        // With someone on, as far as it's counted
        public TimeSpan? On { get; private set; }   // Someone's on now, and counted up to here (null: nobody is)
        public TimeSpan? LastOn { get; set; }       // When someone was last on, as far as it's counted
        public Turn? Next { get; set; }             // Another mode on the same map, until it's sure (TrackMap)
        public long Row { get; set; }               // Its row in history_maps (0: none yet). Set while _save is held for writing

        // Its time with someone on up to a moment, and whether anyone is from then on
        public void Count(TimeSpan until, bool on)
        {
            Played = PlayedBy(until);
            LastOn = on ? until : LastBy(until);
            On = on ? until : null;
        }

        private TimeSpan PlayedBy(TimeSpan until) => On is { } from && until > from ? Played + (until - from) : Played;
        private TimeSpan? LastBy(TimeSpan until) => On is { } from && until > from ? until : LastOn;

        // Over where the next mode began: what was counted since is that one's
        public void EndAt(Turn next) => (Played, Peak, LastOn, On, Next) = (next.Played, next.Peak, next.LastOn, null, null);

        // How it reads at a moment, over then or still on. Its start moves only when the clock was put right since: what it
        // lasted is right, not the date it was thought to start
        public MapPlay As(Moment now, TimeSpan until, bool over = true)
        {
            DateTimeOffset start = now.At(Started);
            if ((start - Start).Duration() > TimeSpan.FromSeconds(5))
                Start = start;
            return new MapPlay(Map, Label, Mode, Start, over ? Start + (until - Started) : null, Peak, (long)PlayedBy(until).TotalSeconds,
                LastBy(until) is { } last ? now.At(last) : null);
        }
    }

    // The mode that may have taken over: its play, counting along, and what the one before it had when it came
    private sealed record Turn(Playing Play, TimeSpan Played, int Peak, TimeSpan? LastOn);

    // Under _lock
    private readonly Dictionary<string, Playing> _mapNow = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Playing Play, TimeSpan At)> _mapLeft = new(StringComparer.OrdinalIgnoreCase);   // What a server gone within Away played
    private readonly List<(string Server, Playing Play, MapPlay As)> _ended = new();   // Over, to be written
    private const int KeepMaps = 400;   // Each server's newest plays, besides the one on now; older ones go as new ones come

    // Another mode on the same map is a play of its own once it has stood this long. GameModeManager runs a new mode's cfg just
    // before it changes the map, so for a moment (a Workshop map downloads first) the map being left has the next one's mode;
    // and a server that starts can say another mode before its map's cfg has run
    private static readonly TimeSpan ModeStands = TimeSpan.FromMinutes(2);

    // The map a status says, or the current one's peak and time with someone on. True when another begins (or the one from
    // before a dropped link goes on): the map log is to be written
    private bool TrackMap(string server, Protocol.StatusSnapshot status, Moment now)
    {
        string map = status.Map.Name;
        if (string.IsNullOrEmpty(map))
            return false;
        if (_mapNow.TryGetValue(server, out Playing? current) && current.Map.Equals(map, StringComparison.OrdinalIgnoreCase))
        {
            int peak = current.Peak;
            current.Peak = Math.Max(peak, status.Players);
            current.Count(now.Clock, status.Players > 0);
            return TrackMode(server, current, peak, status, now);
        }
        CountAll(server, now);   // Who's on played the one before until now
        if (current != null)
        {
            current.Count(now.Clock, false);
            _ended.Add((server, current, current.As(now, now.Clock)));
        }
        if (_mapLeft.Remove(server, out var left) && now.Clock - left.At <= Away && left.Play.Map.Equals(map, StringComparison.OrdinalIgnoreCase))
        {
            left.Play.Peak = Math.Max(left.Play.Peak, status.Players);
            _mapNow[server] = left.Play;
            _ended.RemoveAll(e => e.Play == left.Play);   // Not over after all
        }
        else
            _mapNow[server] = Began(status, now);
        _mapNow[server].Count(now.Clock, status.Players > 0);
        return true;
    }

    private static Playing Began(Protocol.StatusSnapshot status, Moment now) =>
        new() { Map = status.Map.Name, Label = status.Map.Label, Mode = status.Mode.Label, Started = now.Clock, Start = now.Utc, Peak = status.Players };

    // The mode of the map that's on: another one is the map's own while the map is new, else a play of its own from when it
    // came, once it has stood for ModeStands. peak: the current one's before this status. True when one takes over
    private bool TrackMode(string server, Playing current, int peak, Protocol.StatusSnapshot status, Moment now)
    {
        string mode = status.Mode.Label;
        if (mode.Length == 0 || mode.Equals(current.Mode, StringComparison.OrdinalIgnoreCase))
        {
            current.Next = null;   // The mode went back: it was this one all along
            return false;
        }
        if (current.Mode.Length == 0 || now.Clock - current.Started < ModeStands)
        {
            current.Mode = mode;
            return true;
        }
        if (current.Next is not { } next || !mode.Equals(next.Play.Mode, StringComparison.OrdinalIgnoreCase))
            current.Next = next = new Turn(Began(status, now), current.Played, peak, current.LastOn);
        next.Play.Peak = Math.Max(next.Play.Peak, status.Players);
        next.Play.Count(now.Clock, status.Players > 0);
        if (now.Clock - next.Play.Started < ModeStands)
            return false;
        current.EndAt(next);
        _ended.Add((server, current, current.As(now, next.Play.Started)));
        _mapNow[server] = next.Play;
        return true;
    }

    // Under _lock: what the map log is to be told: the plays that are over, and those on now (one server's, or all)
    private List<(string Server, Playing Play, MapPlay As)> TakeMaps(string? server, Moment now)
    {
        var maps = _ended.ToList();
        _ended.Clear();
        maps.AddRange(_mapNow.Where(m => server == null || m.Key.Equals(server, StringComparison.OrdinalIgnoreCase)).Select(m => (m.Key, m.Value, m.Value.As(now, Until(m.Key, now)))));
        return maps;
    }

    // Under _lock: those that couldn't be written wait for the next time (the ones on now are taken again anyway)
    private void PutBack(List<(string Server, Playing Play, MapPlay As)> maps) =>
        _ended.InsertRange(0, maps.Where(m => _mapNow.GetValueOrDefault(m.Server) != m.Play));

    // The plays into their rows, new ones at the end of the log, which is kept short: each server's newest KeepMaps besides
    // the one on now. Their rows' ids, to be set (SetRows) once this is saved
    private static List<(Playing Play, long Row)> WriteMaps(SqliteConnection c, SqliteTransaction t, List<(string Server, Playing Play, MapPlay As)> maps)
    {
        var rows = new List<(Playing, long)>();
        foreach (var (server, play, at) in maps)
        {
            if (play.Row != 0 && PanelDb.Execute(c, t, "UPDATE history_maps SET mode = @mode, started = @started, ended = @ended, peak = @peak, seconds = @seconds, last_on = @last WHERE id = @id",
                    ("@mode", at.Mode), ("@started", at.Start.ToUnixTimeMilliseconds()), ("@ended", at.End?.ToUnixTimeMilliseconds()), ("@peak", at.Peak), ("@seconds", at.Seconds),
                    ("@last", at.LastOn?.ToUnixTimeMilliseconds()), ("@id", play.Row)) > 0)
                continue;
            RunOnce(c, t, AddMapSql, server, at.Map, at.Label, at.Mode, at.Start.ToUnixTimeMilliseconds(), at.End?.ToUnixTimeMilliseconds(), at.Peak, at.Seconds, at.LastOn?.ToUnixTimeMilliseconds());
            rows.Add((play, PanelDb.Scalar<long>(c, t, "SELECT last_insert_rowid()")));
            TrimMaps(c, t, server);
        }
        return rows;
    }

    private void SetRows(List<(Playing Play, long Row)> rows)
    {
        lock (_lock)
            foreach (var (play, row) in rows)
                play.Row = row;
    }

    // A map changed or a server went: into the map log now
    private void SaveMaps(string server)
    {
        Moment now = Now();
        _save.EnterWriteLock();
        try
        {
            List<(string Server, Playing Play, MapPlay As)> maps;
            lock (_lock)
                maps = TakeMaps(server, now);
            List<(Playing, long)> rows = new();
            if (Write(server, (c, t) => rows = WriteMaps(c, t, maps)))
                SetRows(rows);
            else
                lock (_lock)
                    PutBack(maps);
        }
        finally
        {
            _save.ExitWriteLock();
        }
    }
}
