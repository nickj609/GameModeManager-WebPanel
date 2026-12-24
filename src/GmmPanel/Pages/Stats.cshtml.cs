using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// Leaderboards, for everyone: K4-System's ranks, kills (with K/D and HS% boards) and missions, the panel's own play time (all
// time, this week, newest players), maps, and the hall of fame (past seasons' winners, Seasons). Lists about the same thing
// share a tab and are picked beside the search; where servers keep K4 data apart, its boards pick the server too. Players who
// hide their public profile are left off the boards. Bans and mutes have their own page (Bans).
public class StatsModel : PublicListModel
{
    private const int PageSize = 25;
    public const int SeasonsPerPage = 6;
    private readonly History _history;
    private readonly UserPrefs _prefs;
    private readonly MapPictures _maps;
    private readonly Ranks _ranks;
    private readonly Seasons _seasons;

    public StatsModel(PublicData data, History history, UserPrefs prefs, MapPictures maps, Ranks ranks, Seasons seasons) : base(data)
    {
        _ranks = ranks;
        _seasons = seasons;
        static (string, string, string, string)[] If(bool on, params (string, string, string, string)[] lists) => on ? lists : Array.Empty<(string, string, string, string)>();
        Lists = If(ranks.Ready, ("ranks", Ranks.Source, "ranks", "Ranks"))
            .Concat(If(ranks.HasStats, ("kills", Ranks.Source, "statboard", "Kills")))
            // Older servers have no such boards: the Kills board still shows both rates
            .Concat(If(ranks.HasStats && ranks.HasRates, ("kd", Ranks.Source, "kdboard", "K/D"), ("hs", Ranks.Source, "hsboard", "HS%")))
            .Concat(If(ranks.HasTop, ("missions", Ranks.Source, "top", "Missions"))).Concat(Boards).ToArray();
        _maps = maps;
        _history = history;
        _prefs = prefs;
    }

    // K4-System's ranks first, when a server can show them
    public bool ShowsRanks => Current.Source == Ranks.Source;

    public override (string Id, string Source, string List, string Label)[] Lists { get; }
    private static readonly (string Id, string Source, string List, string Label)[] Boards =
    {
        ("played", PanelSource, "played", "All time"),
        ("week", PanelSource, "week", "This week"),
        ("newest", PanelSource, "newest", "Newest"),
        ("maps", PanelSource, "maps", "Maps"),
        ("fame", PanelSource, "fame", "Hall of fame")
    };

    public override string Tab((string Id, string Source, string List, string Label) list) => list.Id switch
    {
        "played" or "week" or "newest" => "Play time",
        "kills" or "kd" or "hs" => "Kills",
        _ => list.Label
    };

    public override string Path => "/stats";
    public override string PageId => "stats";
    public override string Heading => "Stats";   // As the header and the tab call it

    // The hall of fame while it's on (Features), even before the first season ends: its tab says when that is
    public override bool Offered((string Id, string Source, string List, string Label) list) =>
        list.Id == "fame" ? FeatureOn("seasons") : list.Source == Ranks.Source || base.Offered(list);

    // A K4 board where servers keep K4 data apart: each set once, the site's first, named by its servers
    private List<(string Key, List<string> Servers)> ServerSets => ShowsRanks ? _ranks.Picks(Current.List) : new();

    // The set shown: the one with the server picked, else the first
    private string? Pick => ServerSets is { Count: > 0 } sets ? (sets.FirstOrDefault(s => s.Servers.Contains(Srv ?? "", StringComparer.OrdinalIgnoreCase)).Key ?? sets[0].Key) : null;

    public override List<(string Value, string Label, bool On)> Picks
    {
        get
        {
            string? pick = Pick;
            return ServerSets.Select(s => (s.Key, Names(s.Servers), s.Key == pick)).ToList();
        }
    }

    // "Retakes", "Casual, Deathmatch", or "Casual, Deathmatch +2 more"
    private static string Names(List<string> servers) =>
        string.Join(", ", servers.Take(2).Select(ServerNames.Label)) + (servers.Count > 2 ? " " + Lang.F("+{0} more", servers.Count - 2) : "");

    // The hall of fame: its own view, a page of past seasons, the month being counted above the first (Live). MyRank: the
    // viewer's own place on its Rank board when they're not in its top 3 (their play-time place comes with Live)
    public override string? OwnView => Current.Id == "fame" ? "_HallOfFame" : null;
    public List<Seasons.Season> Seasons { get; private set; } = new();
    public int SeasonCount { get; private set; }
    public DateTimeOffset? SeasonEnds { get; private set; }
    public string? RanksDue { get; private set; }
    public Seasons.Live? Live { get; private set; }
    public Ranks.Standing? MyRank { get; private set; }

    protected override async Task LoadPageAsync()
    {
        if (Current.Id != "fame")
            return;
        (Seasons, SeasonCount) = _seasons.Past(Math.Clamp(PageNumber, 1, 1000), SeasonsPerPage);
        SeasonEnds = _seasons.Ends;
        RanksDue = _seasons.RanksDue;
        string? me = Viewer != null && !_prefs.IsHidden(Viewer.SteamId) ? Viewer.SteamId : null;
        if (PageNumber <= 1 && (Live = await _seasons.LiveAsync(DateTimeOffset.UtcNow, me)) != null && me != null && FeatureOn("ranks") && _ranks.Ready
            && !Live.Ranks.Any(w => w.SteamId == me))
            MyRank = await _ranks.OfAsync(me);
    }

    // Old links: the bans boards moved to their own page. Nothing to show (no ranks, play time off): no page
    protected override IActionResult? Instead() => Show switch
    {
        "bans" or "mutes" => LocalRedirect($"/bans?show={Show}&q={Uri.EscapeDataString(Search ?? "")}"),
        _ => Lists.Any(Offered) ? null : NotFound()
    };

    protected override async Task<CommandResult?> OwnListAsync(string search, int page) =>
        ShowsRanks ? Ranks.WithRates(WithoutHidden(await _ranks.BoardAsync(Current.List, search, page, Pick), _prefs))
        : Current.Id == "fame" ? new CommandResult(true, "")   // Its own view (LoadPageAsync)
        : null;

    // Their own row: on the ranks and the play-time boards (Newest and Maps rank no one), unless they hide their profile
    protected override async Task<Dictionary<string, string?>?> MineAsync(string steamId) =>
        _prefs.IsHidden(steamId) ? null
        : ShowsRanks ? RowOf(Ranks.WithRates(await _ranks.BoardAsync(Current.List, steamId, 1, Pick)).Data, steamId)
        : Current.List is "played" or "week" ? RowOf(PanelList(Current.List, steamId, 1), steamId)
        : null;

    // The play-time boards switched off (Site settings, Features)
    protected override bool PanelListsOn => FeatureOn("playtime");

    // The line under the title, for the board shown
    public override string Note => Current.Id switch
    {
        "missions" => "Missions completed in the last 2 weeks.",
        "kills" => "Kills on our servers, with K/D and HS%.",
        // Translated here, as the count goes in (the page's T leaves a translated line as it is)
        "kd" => Lang.N(_ranks.Minimum, "Best K/D of players with {0} kill or more.", "Best K/D of players with {0} kills or more."),
        "hs" => Lang.N(_ranks.Minimum, "Best HS% of players with {0} kill or more.", "Best HS% of players with {0} kills or more."),
        "fame" => "Each month's top players, kept for good.",
        _ when ShowsRanks => "Points earned by playing on our servers.",
        "played" => "Hours played on all our servers, since the panel started counting.",
        "week" => "Hours played this week (from Monday).",
        "maps" => "The maps played lately on all our servers, by time played.",
        _ => "The latest players to join our servers."
    };

    protected override DataPage? PanelList(string list, string search, int page)
    {
        if (list == "maps")
            return Maps(search, page);
        // The same boards the profiles take their places from, worked out once a minute for everyone (History.BoardPage); each
        // player keeps their place on the whole board when searching, and only this page's players are copied
        if (_history.BoardPage(list, search, page, PageSize, _prefs.IsHidden) is not { } board)
            return null;
        var (found, total) = board;
        var rows = found.Select(x => (p: x.Player, x.Value, x.Place)).ToList();
        bool hours = list != "newest";
        // Every board has the same five columns after the player, in the same order where they share one
        List<DataColumn> columns = list switch
        {
            "week" => new() { Col("place", "#", "number"), Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("hours", "This week", "number"), Col("total", "Played", "number"), Col("visits", "Visits", "number"), Col("lastseen", "Last seen", "time") },
            "newest" => new() { Col("place", "", "number"), Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("hours", "Played", "number"), Col("visits", "Visits", "number"), Col("firstseen", "First seen", "time"), Col("lastseen", "Last seen", "time") },
            _ => new() { Col("place", "#", "number"), Col("name", "Player"), Col("steamid", "SteamID", "steamid"), Col("hours", "Played", "number"), Col("visits", "Visits", "number"), Col("firstseen", "First seen", "time"), Col("lastseen", "Last seen", "time") }
        };
        return new DataPage
        {
            Columns = columns,
            Rows = rows.Select(x => new Dictionary<string, string?>
            {
                ["place"] = hours ? Lang.Num(x.Place) : "",   // Newest is no ranking: its place column stays empty, so the boards line up
                ["name"] = x.p.Name,
                ["steamid"] = x.p.SteamId,
                ["hours"] = Format.Hours(hours ? x.Value : _history.Seconds(x.p)),
                ["total"] = Format.Hours(_history.Seconds(x.p)),
                ["visits"] = Lang.Num(x.p.Sessions),
                ["lastseen"] = Format.Ago(x.p.LastSeen),
                ["firstseen"] = Format.Ago(x.p.FirstSeen)
            }).ToList(),
            Page = page,
            PageSize = PageSize,
            Total = total
        };
    }

    // The Maps board: time played, how many times, the busiest moment and when each last ran
    private DataPage Maps(string search, int page)
    {
        var rows = _history.MapTotals()
            .Where(m => search.Length == 0 || m.Map.Contains(search, StringComparison.OrdinalIgnoreCase) || m.Label.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Seconds).ToList();
        return new DataPage
        {
            Columns = new() { Col("place", "#", "number"), Col("map", "Map", "map"), Col("hours", "Played", "number"), Col("plays", "Times", "number"), Col("peak", "Peak", "number"), Col("last", "Last played", "time") },
            Rows = rows.Skip((page - 1) * PageSize).Take(PageSize).Select((m, i) => (Map: m, Place: i, Picture: _maps.RowPicture(m.Map))).Select(x => new Dictionary<string, string?>
            {
                ["place"] = Lang.Num((page - 1) * PageSize + x.Place + 1),
                ["map"] = x.Map.Label.Length > 0 ? x.Map.Label : x.Map.Map,
                ["map.pic"] = x.Picture?.Src,          // Its picture beside the name (the crosshair when there's none), small where there's a small copy
                ["map.srcset"] = x.Picture?.SrcSet,
                ["hours"] = x.Map.Seconds < 60 ? Lang.T("under a minute") : Format.Hours(x.Map.Seconds),
                ["plays"] = Lang.Num(x.Map.Plays),
                ["peak"] = Lang.Num(x.Map.Peak),
                ["last"] = Format.Ago(x.Map.Last)
            }).ToList(),
            Page = page,
            PageSize = PageSize,
            Total = rows.Count
        };
    }

    private static DataColumn Col(string key, string label, string kind = "text") => new() { Key = key, Label = label, Kind = kind };
}
