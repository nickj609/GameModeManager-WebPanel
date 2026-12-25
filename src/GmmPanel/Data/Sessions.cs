using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// Each sign-in on a device (data/panel.db, table sessions): its id rides in the sign-in cookie, and a cookie whose sign-in is
// gone here is turned away on its next request. So My profile can list where someone is signed in and sign out the others (a
// lost phone, a shared PC). Kept: the person, a rough device ("Chrome on Windows"), when it began and was last used; never an
// IP. All of them are in memory too, read when the panel starts. One also ends 30 days after it began, however much it's
// used: a stolen cookie, or a tab left open somewhere, doesn't work for ever.
// Every request asks here, so the lock only ever guards memory: each change is made there, then written once the lock is let
// go. A write the database can't take (a long cleanup or backup holds it) is logged, never turned into an error page; a
// sign-out that couldn't be written is tried again at the next sign-in or sweep (every 30 minutes).
public sealed class Sessions : IDisposable
{
    public const string Key = "sid";   // In the cookie's properties, beside StepUp's time
    private static readonly TimeSpan Idle = TimeSpan.FromHours(13);   // The cookie ends after 12 h unused; then its row goes
    internal static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);   // From its start; the Privacy page and SECURITY.md say so
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(30);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly PanelStore _store;
    private readonly ILogger<Sessions> _logger;
    private readonly object _lock = new();
    private readonly Dictionary<string, Session> _all;
    private readonly HashSet<string> _toDelete = new();   // Ended in memory, not yet in panel.db
    private readonly Timer _sweep;
    internal TimeProvider Time { get; init; } = TimeProvider.System;

    // Steps only ever get added at the end (PanelDb.Ensure)
    private static readonly string[] Schema =
    {
        """
        CREATE TABLE sessions (
            id TEXT NOT NULL PRIMARY KEY,  -- In the sign-in cookie
            steam_id TEXT NOT NULL,
            browser TEXT,
            system TEXT,
            started INTEGER NOT NULL,      -- Unix milliseconds, UTC
            last_seen INTEGER NOT NULL
        );
        """,
        // 2: whether the audit log has this sign-in (Note). Those from before it count as written
        "ALTER TABLE sessions ADD COLUMN noted INTEGER NOT NULL DEFAULT 1;"
    };

    public Sessions(PanelStore store, ILogger<Sessions> logger)
    {
        _store = store;
        _logger = logger;
        store.Db.Ensure("sessions", Schema);
        // sessions.json from before panel.db: it replaces what's here
        store.Db.Import("sessions", "sessions.json", (c, t) =>
        {
            var old = JsonFile.Load<Dictionary<string, Session>>(Path.Combine(store.DataDirectory, "sessions.json"), Json, logger);
            PanelDb.Execute(c, t, "DELETE FROM sessions");
            foreach (var (id, session) in old)
                if (session != null)
                    Insert(c, t, id, session);
        });
        _all = store.Db.Read(c => StoreRows.Query(c, "SELECT * FROM sessions", row => (Id: row.Text("id"), Session: new Session
            {
                SteamId = row.Text("steam_id"), Browser = row.Text("browser"), System = row.Text("system"), Started = row.Time("started"), LastSeen = row.Time("last_seen"),
                Noted = row.Flag("noted")
            })))
            .ToDictionary(s => s.Id, s => s.Session);
        _sweep = new Timer(_ =>
        {
            try { Sweep(); }
            catch (Exception error) { logger.LogWarning(error, "Sessions: the sweep failed"); }   // A timer that throws stops the panel
        }, null, SweepEvery, SweepEvery);
    }

    public void Dispose() => _sweep.Dispose();

    public sealed class Session
    {
        public string SteamId { get; set; } = "";
        public string Browser { get; set; } = "";   // Product names, the same in every language
        public string System { get; set; } = "";
        public DateTimeOffset Started { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public bool Noted { get; set; }   // A staff member's, and in the audit log (StaffSignIn)
    }

    private static void Insert(SqliteConnection c, SqliteTransaction t, string id, Session s) =>
        PanelDb.Execute(c, t, "INSERT OR REPLACE INTO sessions (id, steam_id, browser, system, started, last_seen, noted) VALUES (@id, @steam_id, @browser, @system, @started, @last_seen, @noted)",
            ("@id", id), ("@steam_id", s.SteamId ?? ""), ("@browser", s.Browser), ("@system", s.System), ("@started", StoreRows.Ms(s.Started)), ("@last_seen", StoreRows.Ms(s.LastSeen)), ("@noted", s.Noted ? 1 : 0));

    private static bool Over(Session session, DateTimeOffset now) => now - session.LastSeen > Idle || now - session.Started > MaxAge;

    // A new sign-in: its id for the cookie. One the database couldn't take still works until the panel restarts
    public string Start(string steamId, string? userAgent)
    {
        string id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var now = Time.GetUtcNow();
        var (browser, system) = DeviceOf(userAgent);
        var session = new Session { SteamId = steamId, Browser = browser, System = system, Started = now, LastSeen = now };
        lock (_lock)
            _all[id] = session;
        Persist("sign-in", (c, t) => Insert(c, t, id, session));
        lock (_lock)
            if (!_all.ContainsKey(id))
                _toDelete.Add(id);   // Signed out (from another device) before its row was written: the row goes again
        Sweep();   // Those that are over go with it
        return id;
    }

    // On each request: whether the sign-in still stands, noting it was used (saved at most every few minutes)
    public bool Touch(string? id, string steamId)
    {
        if (string.IsNullOrEmpty(id))
            return false;
        var now = Time.GetUtcNow();
        lock (_lock)
        {
            if (!_all.TryGetValue(id, out Session? session) || session.SteamId != steamId || Over(session, now))
                return false;
            if (now - session.LastSeen <= SaveEvery)
                return true;
            session.LastSeen = now;
        }
        // An UPDATE: a sign-in ended meanwhile isn't brought back
        Persist("last use", (c, t) => PanelDb.Execute(c, t, "UPDATE sessions SET last_seen = @last_seen WHERE id = @id", ("@id", id), ("@last_seen", StoreRows.Ms(now))));
        return true;
    }

    // Whether the audit log has this sign-in, and that it does from now on: true for the one caller who's to write it
    public bool Noted(string id)
    {
        lock (_lock)
            return !_all.TryGetValue(id, out Session? session) || session.Noted;
    }

    public bool Note(string id)
    {
        lock (_lock)
        {
            if (!_all.TryGetValue(id, out Session? session) || session.Noted)
                return false;
            session.Noted = true;
        }
        Persist("audit note", (c, t) => PanelDb.Execute(c, t, "UPDATE sessions SET noted = 1 WHERE id = @id", ("@id", id)));
        return true;
    }

    // Sign-ins that are over (unused for longer than Idle, or older than MaxAge), and sign-outs that couldn't be written
    // before, go from panel.db (every 30 minutes, and at each sign-in)
    internal void Sweep()
    {
        var now = Time.GetUtcNow();
        lock (_lock)
            foreach (string old in _all.Where(s => Over(s.Value, now)).Select(s => s.Key).ToList())
            {
                _all.Remove(old);
                _toDelete.Add(old);
            }
        Delete();
    }

    // What's waiting in _toDelete, in one transaction; kept for the next try when it can't be written
    private void Delete()
    {
        List<string> ids;
        lock (_lock)
        {
            if (_toDelete.Count == 0)
                return;
            ids = _toDelete.ToList();
        }
        if (!Persist("sign-out", (c, t) =>
            {
                foreach (string id in ids)
                    PanelDb.Execute(c, t, "DELETE FROM sessions WHERE id = @id", ("@id", id));
            }))
            return;
        lock (_lock)
            _toDelete.ExceptWith(ids);
    }

    // A change to panel.db once memory has it: false (and a line in the log) when the database couldn't take it
    private bool Persist(string what, Action<SqliteConnection, SqliteTransaction> work)
    {
        try
        {
            _store.Db.Write(work);
            return true;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning("Sessions: a {What} couldn't be saved: {Error}", what, error.Message);
            return false;
        }
    }

    public List<(string Id, Session Session)> Of(string steamId)
    {
        lock (_lock)
            return _all.Where(s => s.Value.SteamId == steamId && !Over(s.Value, Time.GetUtcNow()))
                .OrderByDescending(s => s.Value.LastSeen).Select(s => (s.Key, s.Value)).ToList();
    }

    // Sign out one (only their own) or all but one; how many ended. They end at once; panel.db follows (Delete)
    public int End(string steamId, string? only = null, string? keep = null)
    {
        List<string> ids;
        lock (_lock)
        {
            ids = _all.Where(s => s.Value.SteamId == steamId && (only == null || s.Key == only) && s.Key != keep).Select(s => s.Key).ToList();
            foreach (string id in ids)
            {
                _all.Remove(id);
                _toDelete.Add(id);
            }
        }
        Delete();
        return ids.Count;
    }

    // The browser and system only ("Firefox", "Android"); either may be empty
    public static (string Browser, string System) DeviceOf(string? ua)
    {
        ua ??= "";
        string browser = ua.Contains("Edg/") ? "Edge" : ua.Contains("OPR/") || ua.Contains("Opera") ? "Opera" : ua.Contains("Firefox/") ? "Firefox"
            : ua.Contains("SamsungBrowser") ? "Samsung Internet" : ua.Contains("Chrome/") || ua.Contains("CriOS") ? "Chrome"
            : ua.Contains("Safari/") ? "Safari" : "";
        string system = ua.Contains("iPhone") ? "iPhone" : ua.Contains("iPad") ? "iPad" : ua.Contains("Android") ? "Android"
            : ua.Contains("Windows") ? "Windows" : ua.Contains("Mac OS X") ? "macOS" : ua.Contains("CrOS") ? "ChromeOS"
            : ua.Contains("Linux") ? "Linux" : "";
        return (browser, system);
    }
}
