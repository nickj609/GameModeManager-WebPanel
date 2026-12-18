using System.Text.Json;

namespace GmmPanel.Data;

// What people set about themselves (data/users.json, by SteamID): their Discord username, shown on their profile card and,
// for staff, on their player page; whether their public profile (/u/<steamid>) is hidden, or parts of it, and the background everyone sees on it. Nobody else can change them.
public sealed class UserPrefs
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, Prefs> _users;

    public UserPrefs(PanelStore store)
    {
        _path = Path.Combine(store.DataDirectory, "users.json");
        try
        {
            _users = File.Exists(_path) ? JsonSerializer.Deserialize<Dictionary<string, Prefs>>(File.ReadAllText(_path), Json) ?? new() : new();
        }
        catch (JsonException)
        {
            _users = new();
        }
    }

    public sealed class Prefs
    {
        public string Discord { get; set; } = "";
        public bool Hidden { get; set; }        // Their public profile shows only that it's private (staff still see everything)
        public List<string>? HiddenParts { get; set; }   // Of a public one: what it leaves out (Parts)
        public string Background { get; set; } = "";   // Behind their public profile: a Background's Id; empty is the dust
        public string Banner { get; set; } = "";       // Across the top of their public profile: a picture's Id; empty is the site's default
    }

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

    // One person's preferences changed and saved; someone with nothing set is dropped from the file
    private void Change(string steamId, Action<Prefs> change)
    {
        lock (_lock)
        {
            if (!_users.TryGetValue(steamId, out Prefs? prefs))
                _users[steamId] = prefs = new Prefs();
            change(prefs);
            if (prefs.Discord.Length == 0 && !prefs.Hidden && prefs.HiddenParts == null && prefs.Background.Length == 0 && prefs.Banner.Length == 0)
                _users.Remove(steamId);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_users, Json));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
    }
}
