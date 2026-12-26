using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// A player's public profile, for anyone (/u/<SteamID64>): their Steam picture and name, where they are now, and how much
// they've played and where. Only what's public already (the dashboard, Stats and
// the scoreboard show the same things); staff's notes, chat and sanctions stay on the staff player page. A player can hide
// theirs on My profile, and then the page says only that it's private. They see all of it themselves, marked where others don't.
[EnableRateLimiting("public")]
public class PublicProfileModel : PanelPage
{
    private readonly History _history;
    private readonly SteamProfile _steam;
    private readonly UserPrefs _prefs;
    private readonly Backgrounds _backgrounds;
    private readonly GmmPanel.Agents.Ranks _ranks;
    private readonly Loadouts _loadouts;
    private readonly Seasons _seasons;

    public PublicProfileModel(History history, SteamProfile steam, UserPrefs prefs, Backgrounds backgrounds, GmmPanel.Agents.Ranks ranks, Loadouts loadouts, Seasons seasons)
    {
        _seasons = seasons;
        _loadouts = loadouts;
        _ranks = ranks;
        _backgrounds = backgrounds;
        _history = history;
        _steam = steam;
        _prefs = prefs;
    }

    [BindProperty(SupportsGet = true)]
    public string SteamId { get; set; } = "";

    public History.PlayerRecord? Record { get; private set; }
    public string Name { get; private set; } = "";   // "" when this visitor mustn't have it (Hidden, below): nothing on the page can say it then
    public string? Avatar { get; private set; }
    public bool Hidden { get; private set; }
    public bool Shows(string part) => !Hidden && (Own || _prefs.PartOn(SteamId, part));   // Their own page has everything
    public bool HiddenPart(string part) => Own && (Closed || !_prefs.PartOn(SteamId, part));   // Left out for everyone else, and marked so
    public bool Closed => _prefs.IsHidden(SteamId);
    public string? Discord => Shows("discord") ? _prefs.Discord(SteamId) : null;   // The Discord username they set on My profile, unless they hide it from others (staff see it on theirs)
    public Background? Background { get; private set; }   // Their pick from My profile; null: the dust
    public string? BannerPattern { get; private set; }   // A pattern they picked, drawn by the page (beats the site's banner)
    public bool BannerUnset { get; private set; }         // Nothing picked yet: the map they play most shows
    public string? BannerMap { get; private set; }        // A map they picked: its wide picture
    public Background? Banner { get; private set; }       // Across the top: their pick, else the site's; null: a gradient in the accent colour
    public bool Own => Viewer?.SteamId == SteamId;
    public (string Server, DateTimeOffset Since)? Online { get; private set; }
    public long Played { get; private set; }
    public GmmPanel.Agents.Ranks.Standing? Rank { get; private set; }
    public List<GmmPanel.Agents.Ranks.Mission> Completed { get; private set; } = new();
    public List<GmmPanel.Agents.Ranks.Mission>? Today { get; private set; }   // Only on your own
    public GmmPanel.Agents.Ranks.Stats? Stats { get; private set; }   // K4-System's numbers, under Rank & missions
    public List<GmmPanel.Agents.Ranks.Achievement> Earned { get; private set; } = new();   // Unlocked achievements, newest first
    public int AchievementCount { get; private set; }   // How many there are
    public long PlayedThisWeek { get; private set; }
    public List<Loadouts.Loadout> Saved { get; private set; } = new();   // The loadouts they saved on Skins
    public List<(string Server, long Seconds)> Servers { get; private set; } = new();   // Where they play, the most hours first ("Plays on": the top 3, then the rest)
    // The seasons they placed in (Hall of fame), newest first: their best place, and each board's, of the parts they show
    public List<(string Month, int Place, List<Seasons.Winner> Boards)> Fame { get; private set; } = new();

    // With their play time: each day's of the last 12 weeks (the panel's days), and their most played maps (as long as where
    // they play shows too, as a map can tell the server)
    public const int Weeks = 12;
    public Dictionary<DateOnly, long> Days { get; private set; } = new();
    public DateOnly LastDay { get; private set; }
    public List<History.PlayerMap> TopMaps { get; private set; } = new();

    // Staff with the player history flag somewhere get a link to the full staff page
    public bool StaffLink { get; private set; }

    // Banned now: when that ends ("Never" for a permanent one), or null. From the same list as the public Bans page, asked as a
    // visitor's search there is, so opening profiles can't keep the game servers busy. Not on a hidden profile, which only says
    // that it's private
    public string? BanEnds { get; private set; }

    private async Task<string?> BanAsync()
    {
        var lists = HttpContext.RequestServices.GetRequiredService<PublicData>();
        if (Hidden || !lists.Offers("simpleadmin", "bans"))
            return null;
        var ban = (await lists.PublicAsync("simpleadmin", "bans", 1, SteamId, "active")).Data?.Rows.FirstOrDefault(row => row.GetValueOrDefault("steamid") == SteamId && Format.InForce(row));
        return ban == null ? null : Format.Ends(ban.GetValueOrDefault("created"), ban.GetValueOrDefault("length"), ban.GetValueOrDefault("status"));
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!CommandCatalog.IsSteamId(SteamId))
            return NotFound();
        // Public profiles switched off (Site settings, Features): no page, and nothing links here
        if (!Features.On(HttpContext.RequestServices.GetRequiredService<PanelStore>().Current, "profiles"))
            return NotFound();
        Record = _history.Player(SteamId);
        Hidden = _prefs.IsHidden(SteamId) && !Own;
        // Everything a server or Steam says is asked for at once, and what's late is left out (My profile does the same). A
        // hidden profile shows neither the name (staff who read their history see it, as there) nor the picture
        Task limit = Task.Delay(Waiting.Page);
        var avatar = Hidden ? Task.FromResult<string?>(null) : _steam.AvatarAsync(SteamId);
        var rank = Hidden ? Task.FromResult<Ranks.Standing?>(null) : _ranks.OfAsync(SteamId);   // Boards leave a hidden profile off, so its K4 name stays off too
        // Someone the panel has never seen may be a made-up SteamID: the rest is asked only once K4-System knows them
        if (Record == null && !Own)
            Rank = await rank.Within(limit);
        var ban = Record != null || Own || Rank != null ? BanAsync() : Task.FromResult<string?>(null);
        bool ranks = !Hidden && Shows("ranks") && (Record != null || Own || Rank != null);
        var completed = ranks ? _ranks.CompletedAsync(SteamId) : Task.FromResult<List<Ranks.Mission>?>(null);
        var missions = ranks && Own ? _ranks.MissionsAsync(SteamId) : Task.FromResult<List<Ranks.Mission>?>(null);
        var stats = ranks ? _ranks.StatsAsync(SteamId) : Task.FromResult<Ranks.Stats?>(null);
        var earned = ranks ? _ranks.AchievementsAsync(SteamId) : Task.FromResult<List<Ranks.Achievement>?>(null);
        Rank ??= await rank.Within(limit);
        Avatar = await avatar.Within(limit);
        BanEnds = await ban.Within(limit);
        // The name our servers saw, else the one K4-System saw (it may have been there first, as on the boards), else Steam's
        if (!Hidden || PlayerModel.SeenOn(Record, await ServersWithAsync(PanelPermissions.Need("history"))))
            Name = Record?.Name is { Length: > 0 } seen ? seen : Rank?.Name is { Length: > 0 } ranked ? ranked : _steam.KnownName(SteamId) ?? SteamId;
        if (Viewer != null)
            StaffLink = (await AccessAsync(Selection.Get(HttpContext, Viewer, HttpContext.RequestServices.GetRequiredService<PanelStore>())))
                .Has(PanelPermissions.Need("history"));
        var site = HttpContext.RequestServices.GetRequiredService<PanelStore>().Current.Site;
        BannerPattern = Hidden ? null : BannerPatterns.Find(_prefs.Banner(SteamId));
        BannerUnset = _prefs.Banner(SteamId).Length == 0;
        BannerMap = !Hidden && BannerMaps.Find(_prefs.Banner(SteamId)) is { } map ? HttpContext.RequestServices.GetRequiredService<MapPictures>().WideFor(map) : null;
        Banner = BannerPattern != null || BannerMap != null ? null : (Hidden ? null : _backgrounds.Get(_prefs.Banner(SteamId))) ?? _backgrounds.Get(site.Banner);
        if (Banner is { Kind: not "still" })
            Banner = null;
        if (Hidden)
            return Page();

        Background = _backgrounds.Get(_prefs.Background(SteamId));
        if (Shows("servers"))
        {
            Online = _history.OnlineNow(SteamId);
            if (Record != null)
                Servers = _history.ServersByTime(Record);
            // The one they're on now first
            if (Online is { } on)
                Servers = Servers.OrderByDescending(s => s.Server.Equals(on.Server, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (Record != null)
        {
            Played = _history.Seconds(Record);
            PlayedThisWeek = _history.WeekSeconds(Record);
            if (Shows("playtime"))
            {
                LastDay = PanelTime.Day(DateTimeOffset.UtcNow);
                Days = _history.DaysOf(SteamId, Graph.FirstOfWeeks(LastDay, Weeks));
                if (Shows("servers"))
                    TopMaps = _history.MapsOf(SteamId, 5);
            }
        }
        if (Rank is { HasMissions: true } && Shows("ranks"))
        {
            Completed = await completed.Within(limit) ?? new();
            if (Own)
                Today = await missions.Within(limit) ?? new();
        }
        if (Shows("ranks"))
        {
            Stats = await stats.Within(limit);
            var achievements = await earned.Within(limit) ?? new();
            AchievementCount = achievements.Count;
            Earned = achievements.Where(a => a.Done).OrderByDescending(a => a.Unlocked).ToList();
        }
        if (FeatureOn("skins") && Shows("loadouts"))
            Saved = _loadouts.Of(SteamId);
        if (FeatureOn("seasons"))
            Fame = _seasons.Of(SteamId).Select(s => (s.Month, Boards: s.Boards.Where(b => b.Board == Seasons.RankBoard ? FeatureOn("ranks") && Shows("ranks") : FeatureOn("playtime") && Shows("playtime")).ToList()))
                .Where(s => s.Boards.Count > 0).Select(s => (s.Month, s.Boards.Min(b => b.Place), s.Boards)).ToList();
        // Nobody we know: never seen on a server, by the panel or by K4-System (which may have been there first)
        if (Record == null && Rank == null && Stats == null && Saved.Count == 0)
            Response.StatusCode = 404;
        else
            Numbers = await ProfileNumbers.LoadAsync(HttpContext.RequestServices, SteamId, Stats, Shows("ranks") ? Rank : null,
                Shows("playtime") ? (Played, PlayedThisWeek) : null, limit, (HiddenPart("ranks"), HiddenPart("playtime")));
        return Page();
    }

    // The headline numbers, each with its place on this site's board (none for a hidden or unknown profile)
    public ProfileNumbers Numbers { get; private set; } = new();

    // A server still on the panel (Site settings, Servers): its name links to its page; one that's gone is plain text
    public bool ServerHere(string server) => HttpContext.RequestServices.GetRequiredService<PanelStore>().Current.Servers
        .Any(s => s.Name.Equals(server, StringComparison.OrdinalIgnoreCase));
}
