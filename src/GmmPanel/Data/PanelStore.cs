using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GmmPanel.Data;

// panel.json in the data folder: who may sign in, and which game servers may connect. Edited with the CLI
// (gmmpanel admin add, gmmpanel token new) or by hand; changes are picked up without a restart.
public sealed class PanelData
{
    public List<AdminEntry> Admins { get; set; } = new();
    public List<ServerEntry> Servers { get; set; } = new();
    public string AgentUrl { get; set; } = "";           // Where game servers connect (wss://.../agent), for GameModeManager.json; "" = the panel's own address
    public Dictionary<string, string> Permissions { get; set; } = new();   // Panel area -> admin flag, where it differs from the default (Auth/PanelPermissions.cs)
    public List<LinkEntry> Links { get; set; } = new();   // Icons in the header: the community's Discord, website, store ...
    public List<MenuLink> MenuLinks { get; set; } = new();   // Text links in the header: other web panels (skins, VIP, store) or pages
    public Dictionary<string, PageName> Pages { get; set; } = new();   // Site settings, Menu: the owner's own names and addresses for the header's pages (SitePages)
    public List<OwnPage> OwnPages { get; set; } = new();   // Site settings, Pages: pages the owner wrote (OwnPage.cs)
    public string MenuName { get; set; } = "";           // The header menu holding them when there are 3 or more; "" = "Community"
    public SiteLook Site { get; set; } = new();          // How the panel looks for everyone (Site settings, panel admins)
    public Retention Retention { get; set; } = new();    // How long the panel keeps its own records (Panel page)
    public BackupPlan Backups { get; set; } = new();     // Scheduled backups (Site settings → Backup; BackupSchedule.cs)
    public Dictionary<string, string> BackgroundNames { get; set; } = new();   // Site settings: a background file's display name in the picker
    public Dictionary<string, bool> Integrations { get; set; } = new();   // Site settings, Features: "feature:<id>" switched off (false) is hidden
    public string Rules { get; set; } = "";             // Site settings: the server rules, one per line ("## " starts a section); /rules shows them
    public string PrivacyText { get; set; } = "";       // Site settings: the owner's own part of /privacy, above the panel's
    public string VipPerks { get; set; } = "";          // Site settings: what VIP gives, written as the rules are; /vip shows it
    public string VipTerms { get; set; } = "";          // One line under /vip's tiers: refunds and terms (Markdown links), "" for none
    public string VipLink { get; set; } = "";           // Where /vip's button goes: the owner's own payment page (https)
    public StatsSettings Stats { get; set; } = new();   // Site settings, Features: the K/D and HS% boards' minimum, the hall of fame's size
    public string PublicUrl { get; set; } = "";         // Site settings, Features: the panel's public address (https://panel.example.gg), for search engines (SearchEngines)
}

// Stats' own settings (Site settings, Features): the kills a player needs before the K/D and HS% boards rank them, and how
// many players each month's hall of fame keeps from each board. A value not in the choices (an older file, a hand edit) is
// the default
public sealed class StatsSettings
{
    public int MinKills { get; set; } = 100;
    public int SeasonTop { get; set; } = 10;

    public static readonly int[] MinChoices = { 25, 50, 100, 250, 500, 1000 };   // From 25: the rates need 20 (Ranks.Stats)
    public static readonly int[] TopChoices = { 3, 5, 10, 25 };                   // One page of a board at most

    public int Minimum => MinChoices.Contains(MinKills) ? MinKills : 100;
    public int Top => TopChoices.Contains(SeasonTop) ? SeasonTop : 10;
}

public sealed class AdminEntry
{
    public string SteamId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = Roles.Admin;
    public List<string> Servers { get; set; } = new();   // Empty: every server

    public bool CanUse(string server) => Servers.Count == 0 || Servers.Contains(server, StringComparer.OrdinalIgnoreCase);
}

// The site's own look, for everyone: name, logo, footer, colours and a pattern. Empty or null keeps the built-in default.
// Each viewer can still pick the theme and switch motion off for themselves (the account menu, or the footer).
public sealed class SiteLook
{
    public string Name { get; set; } = "";          // The tab title and the text logo (when there's no logo picture)
    public string Sub { get; set; } = "";           // The small line under the logo ("GameModeManager")
    public string Footer { get; set; } = "";        // The footer's left side
    public bool HomeBanner { get; set; }            // The Servers page opens with a wide banner: the logo, and the tagline under it (_HomeBanner)
    public string HomeBannerPicture { get; set; } = "";   // data/branding/<file>: the owner's own picture for it, or "" for the drawn one
    public string Tagline { get; set; } = "";       // The line under the logo in that banner; "" = "Counter-Strike 2 community", in the reader's language
    // The Servers page's carousel (_HomeCarousel): the player of the week, the leaderboard's top 3 and the missions, each when it's
    // on, over a background that stays still: a Backgrounds Id, or "" for the site's own
    public bool HomePlayer { get; set; }
    public bool HomeBoard { get; set; }
    public bool HomeMissions { get; set; }
    public string HomePlayerBackground { get; set; } = "";
    public bool HomeTop { get; set; } = true;       // Top players this week, and who was new
    public bool HomeNew { get; set; } = true;
    public bool HomeModes { get; set; }             // Under its players: every game mode, with pictures of their maps (_HomeModes)
    public string HomeModesText { get; set; } = ""; // What each mode is, in the owner's words; the usual ones have the panel's (ModeGuide)
    public bool HomeCommands { get; set; }          // Then what players can type in each kind of mode, in the owner's words (_HomeCommands)
    public string HomeCommandsText { get; set; } = "";
    public bool HomeOffers { get; set; }            // Then what there is besides the servers: skins, ranks, the store ... (_HomeOffers)
    public string Logo { get; set; } = "";          // data/branding/<file>, or "" for the built-in logo
    public string FooterLogo { get; set; } = "";    // data/branding/<file>: the footer's own logo, or "" for the logo above
    public string Favicon { get; set; } = "";       // data/branding/<file>: the browser tab's icon, or "" for the panel's crosshair
    public string Accent { get; set; } = "";        // #rrggbb
    public string Warn { get; set; } = "";          // #rrggbb: heads-up states (reports, notes, pauses); "" = orange
    public string Bars { get; set; } = "";          // Header and footer, dark look
    public string BarsLight { get; set; } = "";     // Header and footer, light look; "" = a cool light grey
    public int BarsOpacity { get; set; } = 100;     // The header's and footer's opacity, 70 to 100 percent; below 100 they blur what's behind
    public int PageOpacity { get; set; } = 90;      // Panel opacity: the page's panel over a background, 70 to 100 percent; below 100 it blurs what's behind
    public string Surface { get; set; } = "";       // The page's colour, dark look: solid pages and the panel over a background alike; the
                                                    // light look takes a faint tint of it. "" = the built-in
    // Older settings, read once: the two surfaces Surface replaced (the panel's first) and the pop-up colour, now the theme's
    public string Solid { get; set; } = "";
    public string Panel { get; set; } = "";
    public string Notify { get; set; } = "";
    public string Page { get; set; } = "";          // Behind everything (shows round the backdrop scene's edges and while it loads)
    public string Font { get; set; } = "condensed"; // Titles' font (Fonts below); the text stays Barlow unless it's "system"
    public int LogoHeight { get; set; } = 31;       // The header logo's height, 24 to 48 px
    public string Pattern { get; set; } = "lines";   // none, dots, grid, lines (lines by default, like the example banner)
    public int PatternStrength { get; set; } = 4;     // 1 to 20 (percent); 4 shows on light and dark, and stays behind the text
    public int Radius { get; set; } = 8;            // Corner rounding, 0 to 16 px
    public string Background { get; set; } = "";   // Behind every framed page: "" = the dust in the accent colour, or "own:<file>"; each person can pick another
    public string Banner { get; set; } = "";       // Across the top of public profiles: "" = a gradient in the accent colour, or "own:<file>" (a picture); each player can pick another
    public bool ServerMaps { get; set; } = true;    // A server's page shows its map in its banner; off = a gradient in the accent colour
    public bool Motion { get; set; } = true;        // The backdrop's slow drift and dust, on or off to start with; each person can switch it
    public int Dim { get; set; } = 5;               // How dark the backdrop starts, 0 to 100 percent
    public string Language { get; set; } = "";      // The default language (lang/<code>.json); "" = each browser's own
    public string TimeZone { get; set; } = "";      // The panel's time zone (PanelTime): an IANA id, like Europe/London; "" = the host's (TZ, else UTC in Docker)
    public string Theme { get; set; } = "auto";     // dark, light, or auto (each visitor's device); a viewer can pick their own

    public static readonly string[] Patterns = { "none", "dots", "grid", "lines" };
    // Titles' fonts: the two bundled Barlows, or the device's own (no download, so nothing else to host)
    public static readonly (string Id, string Name)[] Fonts = { ("condensed", "Barlow Condensed"), ("barlow", "Barlow"), ("system", "Your device's font"), ("rounded", "Rounded (where the device has it)") };
    public static string FontOf(string? font) => Fonts.Any(f => f.Id == font) ? font! : "condensed";

    // The logo's height: unset (0, a site saved before it) or out of range is the built-in 31 px
    public int LogoSize => LogoHeight is >= 24 and <= 48 ? LogoHeight : 31;

    // The page colour: Surface, else what an older site set as its panel or page colour
    public string SurfaceColour => IsColour(Surface) ? Surface : IsColour(Panel) ? Panel : IsColour(Solid) ? Solid : "";
    public static readonly string[] Themes = { "dark", "light", "auto" };
    public static string ThemeOf(string? theme) => Themes.Contains(theme) ? theme! : "auto";
    public static bool IsColour(string? value) => value is { Length: 7 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit);

    // The dark look's text is light, so the colours under it must stay dark enough to read it on; the surface colours are
    // for the dark look only (light mode has its own palette). The accent is in both: light enough to see on the dark look
    // (text on it adapts: OnAccent). The heads-up colour: bright enough on dark, and not so pale that it vanishes on light
    // (light mode darkens it for words). Brightness as WCAG's relative luminance (0 to 1).
    public const double MaxSurface = 0.06, MinAccent = 0.03, MinWarn = 0.15, MaxWarnLight = 0.75, MinBarLight = 0.6;

    public const string DefaultAccent = "#d4801a";
    // The hardest surface to read on in each theme: a row under the mouse
    public const string DarkSurface = "#26262b", LightSurface = "#e6e6ea";

    public static double Luminance(string hex)
    {
        double Channel(int i)
        {
            double c = Convert.ToInt32(hex.Substring(i, 2), 16) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    public static double Contrast(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    // The colours that follow from the accent.
    // Text on it. Dark look: white down to 3:1 (bold button text; the default orange is 3.04), and dark on anything paler.
    // Light look: dark or white, whichever reads better, as the buttons beside it have dark text. The dark is the accent's own darkest shade,
    // as pure black looks stuck on; darker still where the accent needs it to reach 4.5:1
    public static string OnAccent(string accent, bool light) => DarkOnAccent(accent, light) ? Shade(accent, accent, 4.5, false, 0.80) : "#ffffff";

    private static bool DarkOnAccent(string accent, bool light) =>
        Contrast(accent, "#ffffff") is var white && (light ? white <= Contrast(accent, "#050505") : white < 3);

    // A main button under the mouse: away from its text, so it only gets easier to read
    public static string AccentHover(string accent, bool light) => Mix(accent, DarkOnAccent(accent, light) ? 255 : 0, 0.18);

    // The accent as a line, a bar or a ring (3:1): as it is where it shows on that theme's page, else moved until it shows on
    // a row under the mouse too. A fill with words on it stays the accent: those words are OnAccent
    public static string Mark(string accent, bool light) =>
        light && Contrast(accent, "#ffffff") >= 3 ? accent : Shade(accent, light ? LightSurface : DarkSurface, 3, lighter: !light, 0);

    // The colour lightened or darkened by start (0 to 1), then further until it has that contrast on the surface
    public static string Shade(string hex, string surface, double min, bool lighter, double start)
    {
        string shade = Mix(hex, lighter ? 255 : 0, start);
        for (int step = 1; Contrast(shade, surface) < min && start + step * 0.04 < 1; step++)
            shade = Mix(hex, lighter ? 255 : 0, start + step * 0.04);
        return shade;
    }

    // A light colour with another's hue but not its darkness: each channel moves by how far the colour's channel sits from
    // its own average (times amount), so a neutral grey changes nothing and a navy turns it faintly blue at the same brightness
    public static string Tint(string light, string hue, double amount)
    {
        int H(int i) => Convert.ToInt32(hue.Substring(i, 2), 16);
        double average = (H(1) + H(3) + H(5)) / 3.0;
        string Channel(int i) => Math.Clamp((int)Math.Round(Convert.ToInt32(light.Substring(i, 2), 16) + (H(i) - average) * amount), 0, 255).ToString("x2");
        return "#" + Channel(1) + Channel(3) + Channel(5);
    }

    // One colour with a share (0 to 1) of another blended in: the light look's faint tint of the surface
    public static string Blend(string hex, string with, double share)
    {
        string Channel(int i)
        {
            int a = Convert.ToInt32(hex.Substring(i, 2), 16), b = Convert.ToInt32(with.Substring(i, 2), 16);
            return ((int)Math.Floor(a + (b - a) * share + 0.5)).ToString("x2");
        }
        return "#" + Channel(1) + Channel(3) + Channel(5);
    }

    private static string Mix(string hex, int toward, double share)
    {
        string Channel(int i)
        {
            int c = Convert.ToInt32(hex.Substring(i, 2), 16);
            return ((int)Math.Floor(c + (toward - c) * share + 0.5)).ToString("x2");   // Half up
        }
        return "#" + Channel(1) + Channel(3) + Channel(5);
    }

    // Why a colour can't be used for that part of the site, or null. Whatever the site's theme, each viewer can pick either
    // one, so a colour both themes use must suit both.
    public static string? ColourProblem(string field, string? hex)
    {
        if (!IsColour(hex))
            return null;
        double l = Luminance(hex!);
        return field switch
        {
            "accent" when l < MinAccent => "That accent is too dark to see on the dark panel. Pick a brighter color.",
            "warn" when l < MinWarn => "That notifications color is too dark to read on the dark panel. Pick a brighter color.",
            "warn" when l > MaxWarnLight => "That notifications color is too pale to see on the light panel. Pick a deeper color.",
            "barslight" when l < MinBarLight => "The light header color must be light, as its text is dark and wouldn't show. Pick a paler color.",
            "bars" or "surface" or "solid" or "panel" or "page" or "notify" when l > MaxSurface => "Header, page and background colors are for the dark look and must be dark, as its text is light and wouldn't show on that.",
            _ => null
        };
    }
}

// A link in the header, as an icon (Panel page)
public sealed class LinkEntry
{
    public string Label { get; set; } = "";
    public string Url { get; set; } = "";
    public string Icon { get; set; } = "link";
    public string Color { get; set; } = "";      // #rrggbb for its icon in the footer, or "" for the site's accent
    public bool NoCard { get; set; }             // A Discord link: no "Join our Discord" card on the server list (its icon stays)

    public static readonly string[] Icons = { "discord", "globe", "steam", "youtube", "twitch", "store", "heart", "chat", "link" };
}

// A link in the header's menu (Site settings, Menu): another site (https://...) or one of the panel's pages (/rules)
public sealed class MenuLink
{
    public const int Max = 6;
    public string Label { get; set; } = "";
    public string Url { get; set; } = "";
    public bool NewTab { get; set; } = true;
    public string Icon { get; set; } = "link";    // Beside it in the phone menu; the header shows text only

    public static readonly string[] Icons = { "link", "crosshair", "star", "store", "trophy", "heart", "shield", "chat", "globe", "players", "stats" };
}

// What Site settings calls the icons of the two lists above, in English (LangTool reads the names here)
public static class IconNames
{
    public static readonly Dictionary<string, string> All = new()
    {
        ["discord"] = "Discord", ["globe"] = "Globe", ["steam"] = "Steam", ["youtube"] = "YouTube", ["twitch"] = "Twitch", ["store"] = "Store",
        ["heart"] = "Heart", ["chat"] = "Chat", ["link"] = "Link", ["crosshair"] = "Crosshair", ["star"] = "Star", ["trophy"] = "Trophy",
        ["shield"] = "Shield", ["players"] = "Players", ["stats"] = "Stats"
    };

    public static string Of(string icon) => All.GetValueOrDefault(icon, icon);
}

public sealed class ServerEntry
{
    public string Name { get; set; } = "";          // The ID: its token, history, links and logs go by it, so it never changes
    public string DisplayName { get; set; } = "";   // What people read (tabs, cards, titles); "" = the ID. Changed any time
    public string About { get; set; } = "";         // The owner's few lines on its public page (Markdown, a paragraph a line); "" = none
    public string TokenHash { get; set; } = "";   // SHA-256 of the server's token, hex. The token itself is never stored
    public string Location { get; set; } = "";    // Where it is: a region or country from ServerPlaces.All, "" = not said
    public List<string> Tags { get; set; } = new();   // The owner's own words about it (Competitive, 128 tick ...), as chips on the server list
}

// Panel admins: everyone in panel.json's list (made by the setup wizard, the Panel page or `gmmpanel admin add`). They can do
// everything, even while every server is offline, and only they see the panel's own settings and audit log. One limited to
// some servers (Servers) may do everything on those, but sees neither the settings nor the audit log. Everyone else
// is a player whose rights on each server come from that server's own admin flags and groups (Auth/Access.cs).
// "owner" is still read from older panel.json files: it's the same as "admin".
public static class Roles
{
    public const string Admin = "admin";
    public const string Player = "player";

    public static bool IsValid(string role) => role is "admin" or "owner";
}

public sealed class PanelStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _lock = new();
    private readonly string _path;
    private readonly TimeProvider _time;
    private static readonly TimeSpan Reread = TimeSpan.FromSeconds(2);
    private PanelData _data = new();
    private bool _loaded;                            // _data came from the file, or was saved to it
    private (DateTime Written, long Length)? _seen;   // The file as it was when it was last read, whether or not it could be (once a good one was)
    private long? _checkedAt;                         // On the running clock: one put back an hour would leave the file unread that long
    private Problem? _problem;

    public PanelStore(string dataDirectory, TimeProvider? time = null)
    {
        Directory.CreateDirectory(dataDirectory);
        DataDirectory = dataDirectory;
        _path = Path.Combine(dataDirectory, "panel.json");
        _time = time ?? TimeProvider.System;
    }

    // Set once the panel has one (the store is made before it)
    public ILogger? Logger { get; set; }

    // Why the panel isn't running on the panel.json that's on disk (Site settings → Status). Line: the one to fix, counted
    // from 1, when the file is there and isn't JSON
    public sealed record Problem(string Error, long? Line, bool Missing);
    public Problem? FileProblem { get { lock (_lock) return _problem; } }

    public string DataDirectory { get; }

    // The records (tickets, notes, history ...): data/panel.db, opened on first use
    public PanelDb Db => _db ??= new PanelDb(DataDirectory, () => Logger);
    private PanelDb? _db;

    // Held for as long as the panel runs on this data folder, so a command that can't work beside it knows (gmmpanel player
    // forget; two containers on one folder see it too). The system lets go of it however the panel ends. Null: something else
    // holds it, still after wait
    public IDisposable? Hold(TimeSpan wait = default)
    {
        long began = _time.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(Path.Combine(DataDirectory, "panel.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (_time.GetElapsedTime(began) >= wait)
                    return null;
                Thread.Sleep(50);
            }
        }
    }

    // Reread the file when it changed, checked at most every 2 seconds. It's edited by hand too: once a good one was read, one
    // that can't be (a comma missing, half saved, gone) changes nothing. The panel goes on with the settings it has, says so
    // once in its log and under Status, and reads the file again when it changes. Before a good one was read there's nothing
    // to go on with: every read throws then, so nobody (the setup page, a cleanup, a save) takes empty settings for real
    public PanelData Current
    {
        get
        {
            lock (_lock)
            {
                if (_checkedAt is { } at && _time.GetElapsedTime(at) < Reread)
                    return _data;
                try
                {
                    Refresh();
                }
                catch (Exception error) when (_loaded && error is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    var cause = error.InnerException as JsonException;
                    var problem = new Problem(cause?.Message ?? error.Message, cause == null ? null : (cause.LineNumber ?? 0) + 1, error is FileNotFoundException);
                    if (problem != _problem)
                        Logger?.LogWarning("panel.json can't be read, so the panel goes on with the settings it had: {Error} It's read again once it's fixed", problem.Error);
                    _problem = problem;
                }
                _checkedAt = _time.GetTimestamp();
                return _data;
            }
        }
    }

    // Whether the panel.json on disk is one the panel can read, looked at now and not up to 2 seconds ago (a backup of it)
    public bool Reads()
    {
        lock (_lock)
        {
            _checkedAt = null;
            _ = Current;
            return _problem == null;
        }
    }

    // As the panel starts, before anything else reads panel.json: null when it was read (or a new panel has none yet), else why
    // the panel can't start. One that's in use (a backup, a virus scanner, an editor saving it) is tried again for this long
    public string? CantStart(TimeSpan wait)
    {
        long began = _time.GetTimestamp();
        while (true)
        {
            try
            {
                lock (_lock)
                    _checkedAt = null;   // A restore may have put another one there a moment ago
                _ = Current;
                return null;
            }
            catch (InvalidDataException error)
            {
                return error.Message;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (_time.GetElapsedTime(began) >= wait)
                    return $"{_path} can't be read: {error.Message} It holds the panel admins and server tokens, so the panel won't run without it. " +
                        "Close what has it open, or let the user the panel runs as read it.";
                Thread.Sleep(250);
            }
        }
    }

    private void Refresh()
    {
        var file = new FileInfo(_path);
        if (!file.Exists)
        {
            if (!_loaded && !IsThere())
                return;   // A new panel: nothing set up yet
            _seen = null;
            throw _loaded ? new FileNotFoundException("The file is gone.") : new IOException("It isn't a file.");
        }
        var found = (file.LastWriteTimeUtc, file.Length);
        if (_seen == found)
            return;
        string text = File.ReadAllText(_path);
        if (_loaded)
            _seen = found;   // Whatever it says, it's read again only once it changes
        _data = Read(text);
        _seen = found;
        _loaded = true;
        if (_problem != null)
            Logger?.LogInformation("panel.json is read again");
        _problem = null;
    }

    // "Doesn't exist" is also what the system says of a file the panel may not look at, or a folder of that name (Docker makes
    // one for a mounted file that isn't there). False only when there's nothing; throws when it can't be told
    private bool IsThere()
    {
        try
        {
            File.GetAttributes(_path);
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    // A section or value written as null where one is needed: its default, as when it isn't in the file. A null in a list or
    // among named values goes. Every page that read it failed, and nothing said why
    private static void FillEmpty(object section)
    {
        if (section.GetType().GetConstructor(Type.EmptyTypes) == null)
            return;
        object defaults = Activator.CreateInstance(section.GetType())!;
        var nullability = new NullabilityInfoContext();
        foreach (PropertyInfo property in section.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanWrite || !property.CanRead || property.PropertyType.IsValueType || property.GetIndexParameters().Length > 0)
                continue;
            object? value = property.GetValue(section);
            if (value == null && nullability.Create(property).WriteState == NullabilityState.NotNull)
                property.SetValue(section, property.GetValue(defaults));
            else if (value is System.Collections.IDictionary named)
            {
                foreach (object key in named.Keys.Cast<object>().Where(key => named[key] == null).ToList())
                    named.Remove(key);
                foreach (object? part in named.Values)
                    FillPart(part);
            }
            else if (value is System.Collections.IList list)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                    if (list[i] == null)
                        list.RemoveAt(i);
                foreach (object? part in list)
                    FillPart(part);
            }
            else
                FillPart(value);
        }
    }

    private static void FillPart(object? part)
    {
        if (part != null && part.GetType().Assembly == typeof(PanelData).Assembly && part.GetType().IsClass)
            FillEmpty(part);
    }

    // Unlike the other stores' files, panel.json never starts empty when it can't be read: that would drop every admin and
    // server token, and reopen the setup wizard to anyone with its code. The panel doesn't start, saying what to do
    private PanelData Read(string text)
    {
        try
        {
            PanelData data = JsonSerializer.Deserialize<PanelData>(text, Json) ?? throw new JsonException("There's nothing in it.");
            // "admins": null isn't "no admins", nor is [null]: that would open the setup wizard again. Any other section left empty
            // has its defaults
            if (data.Admins == null || data.Servers == null)
                throw Empty(data.Admins == null ? "admins" : "servers", "is null");
            if (data.Admins.Contains(null!) || data.Servers.Contains(null!))
                throw Empty(data.Admins.Contains(null!) ? "admins" : "servers", "has a null in it");
            FillEmpty(data);
            OwnPage.FixIds(data);
            return data;
        }
        catch (JsonException error)
        {
            // JSON counts lines from 0 in its message, everyone else from 1
            string why = Regex.Replace(error.Message, @"( Path: \$)?[ |]*LineNumber:.*$", "").TrimEnd('.');
            throw new InvalidDataException($"{_path} can't be read. Line {(error.LineNumber ?? 0) + 1}: {why}. It holds the panel admins and server tokens, so the " +
                "panel won't run without it. Fix that line by hand, or take panel.json from a backup zip (each data/before-restore-*.zip is one).", error);
        }

        JsonException Empty(string section, string problem) => new($"\"{section}\" {problem}. Give it its list, or [] for none.", null,
            text[..Math.Max(0, text.IndexOf($"\"{section}\"", StringComparison.OrdinalIgnoreCase))].Count(c => c == '\n'), null);
    }

    public AdminEntry? FindAdmin(string steamId) =>
        Current.Admins.FirstOrDefault(admin => admin.SteamId == steamId);

    // Which server a token belongs to. Every entry is compared, in fixed time, so timing says nothing about the hashes.
    public ServerEntry? FindServerByToken(string token)
    {
        byte[] hash = Convert.FromHexString(HashToken(token));
        ServerEntry? found = null;
        foreach (ServerEntry server in Current.Servers)
        {
            byte[] stored;
            try { stored = Convert.FromHexString(server.TokenHash); }
            catch (FormatException) { continue; }
            if (CryptographicOperations.FixedTimeEquals(hash, stored))
                found = server;
        }
        return found;
    }

    public void Save(PanelData data)
    {
        lock (_write)
        {
            lock (_lock)
            {
                // Over one that couldn't be read: what was typed into it is kept beside it, and listed under Status
                if (_problem is { Line: not null })
                {
                    string aside = JsonFile.KeepCopy(_path);
                    Logger?.LogWarning("panel.json is written again by a save; the one that couldn't be read is kept as {Aside}", aside);
                }
                _problem = null;
                JsonFile.Save(_path, data, Json);
                // What was saved is what Current gives now, not a reread: a file system that stamps times coarsely (a few
                // milliseconds on Linux) could give two quick saves the same time, and the second would never be read
                _data = JsonSerializer.Deserialize<PanelData>(JsonSerializer.Serialize(data, Json), Json)!;
                var file = new FileInfo(_path);
                _seen = (file.LastWriteTimeUtc, file.Length);
                _loaded = true;
                _checkedAt = null;
            }
            Changed?.Invoke();
        }
    }

    // After this process saved panel.json (the command line's changes are seen when Current next rereads it)
    public event Action? Changed;

    // A copy of panel.json as it is on disk now, for Edit: read under the write lock, so no other change lands between this
    // read and its save (every change goes through Change, TryChange, Edit or AddServer)
    private PanelData Copy()
    {
        lock (_lock)
        {
            _checkedAt = null;
        }
        PanelData current = Current;
        return JsonSerializer.Deserialize<PanelData>(JsonSerializer.Serialize(current, Json), Json)!;
    }

    // One change to panel.json at a time in this process: each reads the file as it is now, changes it and saves it before
    // the next one reads (the command line is another process: its change lands whole, between two of these)
    private readonly object _write = new();

    // Reads, changes and saves as one
    public void Change(Action<PanelData> change)
    {
        using Editing edit = Edit();
        change(edit.Data);
        Save(edit.Data);
    }

    // The same where the change can be refused: why (nothing saved), or null once it's saved
    public string? TryChange(Func<PanelData, string?> change)
    {
        using Editing edit = Edit();
        if (change(edit.Data) is string refused)
            return refused;
        Save(edit.Data);
        return null;
    }

    // For a page handler that checks, changes and saves in steps: holds the write lock until it's disposed, so what's read
    // in Data is still what's on disk when it's saved. Nothing between may await (a lock is held)
    public Editing Edit()
    {
        Monitor.Enter(_write);
        try
        {
            return new Editing(this, Copy());
        }
        catch
        {
            Monitor.Exit(_write);
            throw;
        }
    }

    public sealed class Editing : IDisposable
    {
        private PanelStore? _store;

        internal Editing(PanelStore store, PanelData data)
        {
            _store = store;
            Data = data;
        }

        public PanelData Data { get; }

        public void Dispose()
        {
            if (_store is { } store)
            {
                _store = null;
                Monitor.Exit(store._write);
            }
        }
    }

    public static bool IsServerName(string name) => name.Length is > 0 and <= 40 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    // Adds the server, or gives it a new token (the old one stops working). Returns the token: shown once, only its hash kept.
    public string NewServerToken(string server)
    {
        string token = NewToken();
        // A new token for a server keeps everything else about it (its display name); only the token's hash changes
        Change(data =>
        {
            if (data.Servers.FirstOrDefault(entry => entry.Name.Equals(server, StringComparison.OrdinalIgnoreCase)) is { } existing)
                existing.TokenHash = HashToken(token);
            else
                data.Servers.Add(new ServerEntry { Name = server, TokenHash = HashToken(token) });
        });
        return token;
    }

    // A new server with its display name ("" or its ID: none), as one change: null when a server of that ID is there by now
    // (adding one would replace its token and cut it off). Returns its token, shown once. with: more to save in the same
    // change, only when the server goes in (the setup wizard's agent address)
    public string? AddServer(string server, string? displayName, Action<PanelData>? with = null)
    {
        string token = NewToken();
        string? taken = TryChange(data =>
        {
            if (data.Servers.Any(entry => entry.Name.Equals(server, StringComparison.OrdinalIgnoreCase)))
                return "taken";
            data.Servers.Add(new ServerEntry { Name = server, DisplayName = displayName is { Length: > 0 } shown && shown != server ? shown : "", TokenHash = HashToken(token) });
            with?.Invoke(data);
            return null;
        });
        return taken == null ? token : null;
    }

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

// How long the panel keeps what it records itself, in days (0 = keep it all). A cleanup runs every 6 hours (DataCleanup.cs);
// the Privacy page shows these numbers. Plugins' own data (bans, ranks ...) isn't the panel's to delete.
public sealed class Retention
{
    public int AuditDays { get; set => field = Within(value); } = 365;     // The audit log: sign-ins, refusals, commands
    public int ChatDays { get; set => field = Within(value); } = 30;       // Chat
    public int CountDays { get; set => field = Within(value); } = 400;     // Player counts: the graphs
    public int PlayerDays { get; set => field = Within(value); } = 0;      // Players not seen for this long are forgotten
    public int TicketDays { get; set => field = Within(value); } = 365;    // Answered appeals and reports
    public int LogDays { get; set => field = Within(value); } = 14;        // logs/panel-<date>.log: the panel's own log

    // Typed into panel.json by hand: -1 means for ever too, not "older than tomorrow", and more days than a date can go back
    // would throw at each cleanup
    private static int Within(int days) => Math.Clamp(days, 0, 36_500);

    // The choices the Panel page offers for each, in days (0 = keep it all)
    public static readonly int[] Choices = { 7, 14, 30, 60, 90, 180, 365, 400, 730, 0 };

    public static int Clamp(int days, int fallback) => days == 0 || Choices.Contains(days) ? days : fallback;
}

// The panel's own features the owner can switch off (Site settings, Features): off hides the page, its links and buttons;
// what's saved (old reports, the rules) is kept. Stored as "feature:<id>" in Integrations (its old name); missing means on, except OffByDefault.
public static class Features
{
    // The names and hints are translated where they're shown, T(label): LangTool reads them from here
    public static readonly (string Id, string Label, string What)[] All =
    {
        ("profiles", "Public profiles", "A page for each player. They can hide theirs"),
        ("reports", "Player reports", "Players report others. Staff answer in Appeals & reports"),
        ("appeals", "Ban appeals", "Banned players appeal. Staff answer in Appeals & reports"),
        ("rules", "Rules page", "Linked in the footer and on reports"),
        ("playtime", "Play-time leaderboards", "Play time and Maps on Stats"),
        ("countries", "Player countries", "A world map on server pages and Stats. Never IPs"),
        ("alts", "Linked accounts", "Staff see accounts that shared an IP, and possible ban evasion. Never IPs"),
        ("widget", "Status widget", "A server card and /status.json for websites"),
        ("skins", "Skins", "Players pick their own WeaponPaints skins. Valve can ban servers for it"),
        ("store", "Store", "Players use their cs2-store credits and items. No custom models or gameplay items"),
        ("vip", "VIP", "VIPCore's VIPs for staff, and a VIP page for players"),
        ("ranks", "Ranks & missions", "K4-System's ranks and missions on Stats, profiles and a Missions page"),
        ("seasons", "Hall of fame", "Each month's top players on Stats, and a badge on their profile"),
        ("rankbadge", "Rank badge", "A player's K4 rank in their account menu"),
        ("search", "Search engines", "Lists the public pages in search results. Needs the public address below"),
        ("staff", "Staff page", "Admins and moderators who choose to be listed, on a public page")
    };

    // Off until the owner turns them on
    private static readonly HashSet<string> OffByDefault = new() { "skins", "store", "vip", "ranks", "rankbadge", "search", "staff" };

    // Unset, these follow another: the hall of fame is on while ranks are
    private static readonly Dictionary<string, string> Follows = new() { ["seasons"] = "ranks" };

    public static bool On(PanelData data, string id) => data.Integrations.TryGetValue("feature:" + id, out bool on) ? on
        : Follows.TryGetValue(id, out string? leader) ? On(data, leader) : !OffByDefault.Contains(id);

    // What Features saves for a switch: nothing (null) for one left as it follows, so it goes on following
    public static bool? Saved(string id, bool on, Func<string, bool> picked) => Follows.TryGetValue(id, out string? leader) && picked(leader) == on ? null : on;
}

