using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// Leaderboards, for everyone: K4-System's ranks, kills and missions, the panel's own play time (all time, this week, newest
// players) and maps. Lists about the same thing share a tab and are picked beside the search. Players who hide their public
// profile are left off the boards. Bans and mutes have their own page (Bans).
public class StatsModel : PublicListModel
{
    private const int PageSize = 25;
    private readonly History _history;
    private readonly UserPrefs _prefs;
    private readonly MapPictures _maps;
    private readonly Ranks _ranks;

    public StatsModel(PublicData data, History history, UserPrefs prefs, MapPictures maps, Ranks ranks) : base(data)
    {
        _ranks = ranks;
        Lists = (ranks.Ready ? new[] { ("ranks", Ranks.Source, "ranks", "Ranks") } : Array.Empty<(string, string, string, string)>())
            .Concat(ranks.HasStats ? new[] { ("kills", Ranks.Source, "statboard", "Kills") } : Array.Empty<(string, string, string, string)>())
            .Concat(ranks.HasTop ? new[] { ("missions", Ranks.Source, "top", "Missions") } : Array.Empty<(string, string, string, string)>()).Concat(Boards).ToArray();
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
        ("maps", PanelSource, "maps", "Maps")
    };

    public override string Tab((string Id, string Source, string List, string Label) list) => list.Id is "played" or "week" or "newest" ? "Play time" : list.Label;

    public override string Path => "/stats";
    public override string PageId => "stats";
    public override string Heading => "Stats";   // As the header and the tab call it

    public override bool Offered((string Id, string Source, string List, string Label) list) => list.Source == Ranks.Source || base.Offered(list);

    // Old links: the bans boards moved to their own page. Nothing to show (no ranks, play time off): no page
    protected override IActionResult? Instead() => Show switch
    {
        "bans" or "mutes" => LocalRedirect($"/bans?show={Show}&q={Uri.EscapeDataString(Search ?? "")}"),
        _ => Lists.Any(Offered) ? null : NotFound()
    };

    protected override async Task<CommandResult?> OwnListAsync(string search, int page) =>
        ShowsRanks ? Ranks.WithRates(WithoutHidden(await _ranks.BoardAsync(Current.List, search, page), _prefs)) : null;

    // Their own row: on the ranks and the play-time boards (Newest and Maps rank no one), unless they hide their profile
    protected override async Task<Dictionary<string, string?>?> MineAsync(string steamId) =>
        _prefs.IsHidden(steamId) ? null
        : ShowsRanks ? RowOf(Ranks.WithRates(await _ranks.BoardAsync(Current.List, steamId, 1)).Data, steamId)
        : Current.List is "played" or "week" ? RowOf(PanelList(Current.List, steamId, 1), steamId)
        : null;

    // The play-time boards switched off (Site settings, Features)
    protected override bool PanelListsOn => FeatureOn("playtime");

    // The line under the title, for the board shown
    public override string Note => Current.Id switch
    {
        "missions" => "Missions completed in the last 2 weeks.",
        "kills" => "Kills on our servers, with K/D and HS%.",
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
        // The same boards the profiles take their places from (History.Board)
        var ordered = list switch
        {
            "played" or "week" => _history.Board(list == "week", _prefs.IsHidden),
            "newest" => _history.All().Where(p => !_prefs.IsHidden(p.SteamId)).OrderByDescending(p => p.FirstSeen).Select(p => (Player: p, Value: 0L)).ToList(),
            _ => null
        };
        if (ordered == null)
            return null;
        // Each player keeps their place on the whole board when searching
        var rows = ordered.Select((x, i) => (p: x.Player, x.Value, Place: i + 1))
            .Where(x => search.Length == 0 || x.p.SteamId == search || x.p.Names.Any(n => n.Contains(search, StringComparison.OrdinalIgnoreCase))).ToList();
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
            Rows = rows.Skip((page - 1) * PageSize).Take(PageSize).Select((x, i) => new Dictionary<string, string?>
            {
                ["place"] = hours ? x.Place.ToString() : "",   // Newest is no ranking: its place column stays empty, so the boards line up
                ["name"] = x.p.Name,
                ["steamid"] = x.p.SteamId,
                ["hours"] = Format.Hours(hours ? x.Value : _history.Seconds(x.p)),
                ["total"] = Format.Hours(_history.Seconds(x.p)),
                ["visits"] = x.p.Sessions.ToString("N0"),
                ["lastseen"] = Format.Ago(x.p.LastSeen),
                ["firstseen"] = Format.Ago(x.p.FirstSeen)
            }).ToList(),
            Page = page,
            PageSize = PageSize,
            Total = rows.Count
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
                ["place"] = ((page - 1) * PageSize + x.Place + 1).ToString(),
                ["map"] = x.Map.Label.Length > 0 ? x.Map.Label : x.Map.Map,
                ["map.pic"] = x.Picture?.Src,          // Its picture beside the name (the crosshair when there's none), small where there's a small copy
                ["map.srcset"] = x.Picture?.SrcSet,
                ["hours"] = x.Map.Seconds < 60 ? "<1 min" : Format.Hours(x.Map.Seconds),
                ["plays"] = x.Map.Plays.ToString("N0"),
                ["peak"] = x.Map.Peak.ToString(),
                ["last"] = Format.Ago(x.Map.Last)
            }).ToList(),
            Page = page,
            PageSize = PageSize,
            Total = rows.Count
        };
    }

    private static DataColumn Col(string key, string label, string kind = "text") => new() { Key = key, Label = label, Kind = kind };
}
