using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// One server, for everyone: the owner's lines about it, what it's playing, who's on, how busy it's been (24 hours, 7 days,
// and each day of 30 with how much of it the server was up) and the week's most played there
// Staff also get each player's SteamID, linked to their history.
[EnableRateLimiting("public")]
public class ServerInfoModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly History _history;
    private readonly MapPictures _maps;
    private readonly SteamProfile _steam;
    private readonly UserPrefs _prefs;
    private readonly Backgrounds _backgrounds;

    public ServerInfoModel(PanelStore store, AgentRegistry registry, History history, MapPictures maps, SteamProfile steam, UserPrefs prefs, Backgrounds backgrounds)
    {
        _backgrounds = backgrounds;
        _prefs = prefs;
        _store = store;
        _registry = registry;
        _history = history;
        _maps = maps;
        _steam = steam;
    }

    [BindProperty(SupportsGet = true)]
    public string Name { get; set; } = "";

    public ServerView View { get; private set; } = null!;
    public List<(DateTimeOffset At, int Players, int Max)> Week { get; private set; } = new();
    public Dictionary<string, DateTimeOffset> Since { get; private set; } = new();
    public bool Staff { get; private set; }
    public bool CanManage { get; private set; }

    // The map's picture (data/maps) for the header's square, and the Steam pictures already known for who's on
    public string? ArtFor(string map) => _maps.UrlFor(map);

    // The banner: the map's full-size picture among the backgrounds (CS2's menu scenes, or the owner's file named after it),
    // else its wide copy (a Workshop map's Steam preview), else its thumbnail
    public string? BannerFor(string map) =>
        _backgrounds.Pictures().FirstOrDefault(b => b.Map.Equals(map, StringComparison.OrdinalIgnoreCase))?.Url ?? _maps.WideFor(map) ?? _maps.UrlFor(map);
    public (List<(string Country, int Players)> Countries, int Other, int Total)? Countries { get; private set; }   // Player countries (Features: countries)
    public List<History.MapPlay> Maps { get; private set; } = new();   // The last maps played, the current one first
    public string? AvatarOf(string steamId) => _steam.KnownAvatar(steamId);

    // The month: each day's busiest moment (the panel's days, the oldest first), how much of it the server was up (null:
    // nothing to go on), and the week's most played here (Features: playtime)
    public const int MonthDays = 30;
    public int?[] Month { get; private set; } = Array.Empty<int?>();
    public DateOnly MonthFirst { get; private set; }
    public double? Uptime { get; private set; }
    public List<(History.PlayerRecord Player, long Seconds)>? Top { get; private set; }
    public string About { get; private set; } = "";   // The owner's lines (Site settings → Servers)

    // Someone with a hidden profile has no name here, except for themselves and staff who read player history
    public bool IsHidden(string steamId) => _prefs.IsHidden(steamId) && !Staff && Viewer?.SteamId != steamId;

    public async Task<IActionResult> OnGetAsync()
    {
        ServerEntry? entry = _store.Current.Servers.FirstOrDefault(s => s.Name.Equals(Name, StringComparison.OrdinalIgnoreCase));
        if (entry == null || (Viewer != null && !Viewer.CanUse(entry.Name)))
            return NotFound();
        View = _registry.Get(entry.Name);
        About = entry.About;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateOnly today = PanelTime.Day(now);
        MonthFirst = today.AddDays(1 - MonthDays);
        DateTimeOffset monthStart = PanelTime.FromLocal(MonthFirst.ToDateTime(TimeOnly.MinValue));
        var month = _history.Counts(View.Name, monthStart - History.MaxGap);   // From a little before, so the first sample's gap is known
        Week = month.Where(c => c.At >= now.AddDays(-7)).ToList();
        Month = History.DailyPeaks(month, MonthFirst, MonthDays, PanelTime.Zone);
        Uptime = History.Uptime(month.Select(c => c.At), monthStart, now, _history.SampledBefore(View.Name, monthStart));
        // The week's most played, from Monday: never anyone who hides their profile, their play time or where they play
        Task? avatars = null;
        if (FeatureOn("playtime"))
        {
            Top = _history.TopOn(View.Name, Graph.FirstOfWeeks(today, 1), 5, id => !_prefs.Shows(id, "playtime") || !_prefs.Shows(id, "servers"));
            var missing = Top.Select(t => t.Player.SteamId).Where(id => _steam.KnownAvatar(id) == null).Select(id => _steam.AvatarAsync(id)).ToList();
            if (missing.Count > 0)
                avatars = Task.WhenAny(Task.WhenAll(missing), Task.Delay(1500));
        }
        Maps = _history.RecentMaps(View.Name, 8);
        if (FeatureOn("countries"))
            Countries = _history.Countries(View.Name, DateTimeOffset.UtcNow.AddDays(-30));
        Since = _history.OnlineOn(View.Name);
        foreach (RosterEntry p in (View.Status?.Roster ?? new()).Where(p => _steam.KnownAvatar(p.SteamId) == null).Take(8))
            _ = _steam.AvatarAsync(p.SteamId);   // In the background: the page never waits on Steam
        if (Viewer != null)
        {
            Access access = await AccessAsync(View.Name);
            Staff = access.Has(PanelPermissions.Need("history"));
            CanManage = access.CanManage || access.CanAdminister;
        }
        if (avatars != null)
            await avatars;   // Their Steam pictures, waited for 1.5 s at most (the rest show next time)
        return Page();
    }
}
