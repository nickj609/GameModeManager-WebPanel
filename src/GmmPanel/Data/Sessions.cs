using System.Text.Json;

namespace GmmPanel.Data;

// Each sign-in on a device (data/sessions.json): its id rides in the sign-in cookie, and a cookie whose sign-in is gone here
// is turned away on its next request. So My profile can list where someone is signed in and sign out the others (a lost
// phone, a shared PC). Kept: the person, a rough device ("Chrome on Windows"), when it began and was last used; never an IP.
public sealed class Sessions
{
    public const string Key = "sid";   // In the cookie's properties, beside StepUp's time
    private static readonly TimeSpan Idle = TimeSpan.FromHours(13);   // The cookie ends after 12 h unused; then its row goes
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, Session> _all;

    public Sessions(PanelStore store)
    {
        _path = Path.Combine(store.DataDirectory, "sessions.json");
        try
        {
            _all = File.Exists(_path) ? JsonSerializer.Deserialize<Dictionary<string, Session>>(File.ReadAllText(_path), Json) ?? new() : new();
        }
        catch (JsonException)
        {
            _all = new();
        }
    }

    public sealed class Session
    {
        public string SteamId { get; set; } = "";
        public string Browser { get; set; } = "";   // Product names, the same in every language
        public string System { get; set; } = "";
        public DateTimeOffset Started { get; set; }
        public DateTimeOffset LastSeen { get; set; }
    }

    // A new sign-in: its id for the cookie
    public string Start(string steamId, string? userAgent)
    {
        string id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            Prune(now);
            var (browser, system) = DeviceOf(userAgent);
            _all[id] = new Session { SteamId = steamId, Browser = browser, System = system, Started = now, LastSeen = now };
            Save();
        }
        return id;
    }

    // On each request: whether the sign-in still stands, noting it was used (saved at most every few minutes)
    public bool Touch(string? id, string steamId)
    {
        if (string.IsNullOrEmpty(id))
            return false;
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            if (!_all.TryGetValue(id, out Session? session) || session.SteamId != steamId || now - session.LastSeen > Idle)
                return false;
            if (now - session.LastSeen > SaveEvery)
            {
                session.LastSeen = now;
                Save();
            }
            return true;
        }
    }

    public List<(string Id, Session Session)> Of(string steamId)
    {
        lock (_lock)
            return _all.Where(s => s.Value.SteamId == steamId && DateTimeOffset.UtcNow - s.Value.LastSeen <= Idle)
                .OrderByDescending(s => s.Value.LastSeen).Select(s => (s.Key, s.Value)).ToList();
    }

    // Sign out one (only their own) or all but one; how many ended
    public int End(string steamId, string? only = null, string? keep = null)
    {
        lock (_lock)
        {
            var ids = _all.Where(s => s.Value.SteamId == steamId && (only == null || s.Key == only) && s.Key != keep).Select(s => s.Key).ToList();
            foreach (string id in ids)
                _all.Remove(id);
            if (ids.Count > 0)
                Save();
            return ids.Count;
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (string id in _all.Where(s => now - s.Value.LastSeen > Idle).Select(s => s.Key).ToList())
            _all.Remove(id);
    }

    private void Save()
    {
        string temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_all, Json));
        File.Move(temp, _path, overwrite: true);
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
