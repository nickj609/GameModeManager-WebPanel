using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// What people set about themselves (data/panel.db, table users, by SteamID): their Discord username, shown on their profile
// card and, for staff, on their player page; whether their public profile (/u/<steamid>) is hidden, or parts of it, and the
// background everyone sees on it. Nobody else can change them. All of them are in memory too, read when the panel starts.
public sealed class UserPrefs
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly PanelStore _store;
    private readonly object _lock = new();
    private readonly Dictionary<string, Prefs> _users;

    // Steps only ever get added at the end (PanelDb.Ensure). One row a person, their Prefs as JSON: nothing queries them, and
    // a new setting needs no new column
    private static readonly string[] Schema =
    {
        """
        CREATE TABLE users (
            steam_id TEXT NOT NULL PRIMARY KEY,
            prefs TEXT NOT NULL
        );
        """
    };

    public UserPrefs(PanelStore store, ILogger<UserPrefs> logger)
    {
        _store = store;
        store.Db.Ensure("users", Schema);
        // users.json from before panel.db (or an old backup restored): it replaces what's here
        store.Db.Import("users", "users.json", (c, t) =>
        {
            var old = JsonFile.Load<Dictionary<string, Prefs>>(Path.Combine(store.DataDirectory, "users.json"), Json, logger);
            PanelDb.Execute(c, t, "DELETE FROM users");
            foreach (var (steamId, prefs) in old)
                if (prefs != null)
                    Write(c, t, steamId, prefs);
        });
        _users = store.Db.Read(c => StoreRows.Query(c, "SELECT steam_id, prefs FROM users", row => (SteamId: row.Text("steam_id"), Prefs: row.FromJson<Prefs>("prefs"))))
            .ToDictionary(u => u.SteamId, u => u.Prefs);
    }

    private static void Write(SqliteConnection c, SqliteTransaction t, string steamId, Prefs prefs) =>
        PanelDb.Execute(c, t, "INSERT INTO users (steam_id, prefs) VALUES (@steam_id, @prefs) ON CONFLICT (steam_id) DO UPDATE SET prefs = excluded.prefs",
            ("@steam_id", steamId), ("@prefs", StoreRows.ToJson(prefs)));

    public sealed class Prefs
    {
        public string Discord { get; set; } = "";
        public bool Hidden { get; set; }        // Their public profile shows only that it's private (staff still see everything)
        public List<string>? HiddenParts { get; set; }   // Of a public one: what it leaves out (Parts)
        public string Background { get; set; } = "";   // Behind their public profile: a Background's Id; empty is the dust
        public string Banner { get; set; } = "";       // Across the top of their public profile: a picture's Id; empty is the site's default
        public bool Staff { get; set; }                // Staff who chose to be listed on the public Staff page (off until they choose)
    }

    // Staff page (Features: Staff page): whether they chose to be listed, and everyone who did. The page still checks each is staff
    public bool ListsStaff(string steamId)
    {
        lock (_lock)
            return _users.TryGetValue(steamId, out Prefs? prefs) && prefs.Staff;
    }

    public List<string> ListedStaff()
    {
        lock (_lock)
            return _users.Where(u => u.Value.Staff).Select(u => u.Key).Order(StringComparer.Ordinal).ToList();
    }

    public void SetListsStaff(string steamId, bool listed) => Change(steamId, prefs => prefs.Staff = listed);

    // The background they picked, or empty. The picture may be gone since: look it up before showing it
    public string Background(string steamId)
    {
        lock (_lock)
            return _users.TryGetValue(steamId, out Prefs? prefs) ? prefs.Background : "";
    }

    public void SetBackground(string steamId, string id) => Change(steamId, prefs => prefs.Background = id);

    // The banner they picked, or empty (the site's default). Look it up before showing it, as the background
    public string Banner(string steamId)
    {
        lock (_lock)
            return _users.TryGetValue(steamId, out Prefs? prefs) ? prefs.Banner : "";
    }

    public void SetBanner(string steamId, string id) => Change(steamId, prefs => prefs.Banner = id);

    public bool IsHidden(string steamId)
    {
        lock (_lock)
            return _users.TryGetValue(steamId, out Prefs? prefs) && prefs.Hidden;
    }

    // Whether anyone hides their profile: without that, no list needs counting again (Ranks)
    public bool AnyHidden
    {
        get { lock (_lock) return _users.Values.Any(p => p.Hidden); }
    }

    public void SetHidden(string steamId, bool hidden) => Change(steamId, prefs => prefs.Hidden = hidden);

    // What a public profile can leave out, with its name on My profile
    public static readonly (string Id, string Label)[] Parts =
    {
        ("servers", "Servers and last seen"), ("playtime", "Play time"), ("country", "Country"), ("ranks", "Rank and missions"), ("loadouts", "Loadouts"), ("discord", "Discord")   // Discord: staff see it anyway
    };

    // Whether others see this part of their profile; a hidden profile shows none
    public bool Shows(string steamId, string part)
    {
        lock (_lock)
            return !_users.TryGetValue(steamId, out Prefs? prefs) || (!prefs.Hidden && prefs.HiddenParts?.Contains(part) != true);
    }

    // The same, whether or not the whole profile is hidden: what's ticked on My profile
    public bool PartOn(string steamId, string part)
    {
        lock (_lock)
            return !_users.TryGetValue(steamId, out Prefs? prefs) || prefs.HiddenParts?.Contains(part) != true;
    }

    public void SetHiddenParts(string steamId, List<string> parts) => Change(steamId, prefs => prefs.HiddenParts = parts.Count == 0 ? null : parts);

    public string? Discord(string steamId)
    {
        lock (_lock)
            return _users.TryGetValue(steamId, out Prefs? prefs) && prefs.Discord.Length > 0 ? prefs.Discord : null;
    }

    // Discord's usernames: 2 to 32 characters, lowercase letters, digits, _ and . (the old name#1234 too)
    public static bool IsDiscordName(string name) =>
        name.Length is >= 2 and <= 37 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '#');

    public void SetDiscord(string steamId, string name) => Change(steamId, prefs => prefs.Discord = name);

    // One person's preferences changed (on a copy) and saved, then kept; someone with nothing set has no row
    private void Change(string steamId, Action<Prefs> change)
    {
        lock (_lock)
        {
            Prefs prefs = _users.TryGetValue(steamId, out Prefs? had) ? JsonSerializer.Deserialize<Prefs>(StoreRows.ToJson(had), Json)! : new Prefs();
            change(prefs);
            bool none = prefs.Discord.Length == 0 && !prefs.Hidden && prefs.HiddenParts == null && prefs.Background.Length == 0 && prefs.Banner.Length == 0 && !prefs.Staff;
            _store.Db.Write((c, t) =>
            {
                if (none)
                    PanelDb.Execute(c, t, "DELETE FROM users WHERE steam_id = @steam_id", ("@steam_id", steamId));
                else
                    Write(c, t, steamId, prefs);
            });
            if (none)
                _users.Remove(steamId);
            else
                _users[steamId] = prefs;
        }
    }
}
