using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// One server, for everyone: the owner's lines about it, what it's playing, how busy it's been (24 hours, 7 days or 30, each
// with its peak and how much of it the server was up), who's on, the week's top players there and the recent maps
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

    // The players graph's range (?range=7d), so the switch works without the script and a link keeps it
    [BindProperty(SupportsGet = true, Name = "range")]
    public string? RangeAsked { get; set; }

    public ServerView View { get; private set; } = null!;

    // The players graph's three ranges, each with its samples, busiest moment and how much of it the server was up (null:
    // nothing to go on); Shown is the one the page opens on
    public sealed record PlayerRange(string Key, string Short, string Name, string Label, DateTimeOffset From,
        List<(DateTimeOffset At, int Players, int Max)> Samples, int Peak, double? Uptime);
    public List<PlayerRange> Ranges { get; private set; } = new();
    public string Shown { get; private set; } = "24h";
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

    // The month's days, each its busiest moment (the panel's days, the oldest first), for screen readers under the 30-day
    // graph; and the week's top players here (Features: playtime)
    public const int MonthDays = 30;
    public int?[] Month { get; private set; } = Array.Empty<int?>();
    public DateOnly MonthFirst { get; private set; }
    public List<(History.PlayerRecord Player, long Seconds)>? Top { get; private set; }
    public string About { get; private set; } = "";   // The owner's lines (Site settings → Servers)

    // Someone with a hidden profile has no name here, except for themselves and staff who read player history
    public bool IsHidden(string steamId) => _prefs.IsHidden(steamId) && !Staff && Viewer?.SteamId != steamId;

    // What the open page shows that only a reload can change: its banner, map and buttons
    private string Shows => $"{(View.Online ? 1 : 0)}{View.Status?.Map.Name}";
    public string LiveUrl => $"/server/{Uri.EscapeDataString(View.Name)}?handler=Live&shown={Uri.EscapeDataString(Shows)}";

    private ServerEntry? Find()
    {
        ServerEntry? entry = _store.Current.Servers.FirstOrDefault(s => s.Name.Equals(Name, StringComparison.OrdinalIgnoreCase));
        if (entry == null || (Viewer != null && !Viewer.CanUse(entry.Name)))
            return null;
        View = _registry.Get(entry.Name);
        About = entry.About;
        return entry;
    }

    // Who's on and the stat strip, every 30 s while the page is open; another map, or the server gone or back, loads the page again
    public async Task<IActionResult> OnGetLiveAsync(string? shown)
    {
        if (Find() == null)
            return NotFound();
        if (shown != Shows)
        {
            Response.Headers["HX-Refresh"] = "true";
            return new EmptyResult();
        }
        await LoadOnAsync();
        return Partial("_ServerLive", this);
    }

    // Who's on, for how long, and whether the viewer may open them as staff
    private async Task LoadOnAsync()
    {
        Since = _history.OnlineOn(View.Name);
        foreach (RosterEntry p in (View.Status?.Roster ?? new()).Where(p => _steam.KnownAvatar(p.SteamId) == null).Take(8))
            _ = _steam.AvatarAsync(p.SteamId);   // In the background: the page never waits on Steam
        if (Viewer != null)
        {
            Access access = await AccessAsync(View.Name);
            Staff = access.Has(PanelPermissions.Need("history"));
            CanManage = access.CanManage || access.CanAdminister;
        }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (Find() == null)
            return NotFound();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateOnly today = PanelTime.Day(now);
        MonthFirst = today.AddDays(1 - MonthDays);
        DateTimeOffset monthStart = PanelTime.FromLocal(MonthFirst.ToDateTime(TimeOnly.MinValue));
        var month = _history.Counts(View.Name, monthStart - History.MaxGap);   // From a little before, so the first sample's gap is known
        Month = History.DailyPeaks(month, MonthFirst, MonthDays, PanelTime.Zone);
        bool sampledBefore = _history.SampledBefore(View.Name, monthStart);
        (DateTimeOffset From, List<(DateTimeOffset At, int Players, int Max)> Samples, int Peak, double? Up) Of(DateTimeOffset from)
        {
            var samples = month.Where(c => c.At >= from).ToList();
            return (from, samples, samples.Count == 0 ? 0 : samples.Max(c => c.Players),
                History.Uptime(month.Select(c => c.At), from, now, sampledBefore || month.Any(c => c.At < from)));
        }
        var (day, week, all) = (Of(now.AddHours(-24)), Of(now.AddDays(-7)), Of(monthStart));
        Ranges =
        [
            new("24h", T("24h"), T("Last 24 hours"), F("Players over the last 24 hours, peak {0}", Num(day.Peak)), day.From, day.Samples, day.Peak, day.Up),
            new("7d", T("7d"), T("Last 7 days"), F("Players over the last 7 days, peak {0}", Num(week.Peak)), week.From, week.Samples, week.Peak, week.Up),
            new("30d", T("30d"), T("Last 30 days"), F("Players over the last 30 days, peak {0}", Num(all.Peak)), all.From, all.Samples, all.Peak, all.Up)
        ];
        Shown = Ranges.Any(r => r.Key == RangeAsked) ? RangeAsked! : "24h";
        // The week's top players, from Monday: never anyone who hides their profile, their play time or where they play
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
        await LoadOnAsync();
        if (avatars != null)
            await avatars;   // Their Steam pictures, waited for 1.5 s at most (the rest show next time)
        return Page();
    }
}
