using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Pages;

// Leaderboards, for everyone: the panel's own boards from player history: most played of all time, this week, and the
// newest players, then CS2-SimpleAdmin's bans and mutes. Players who hide their public profile are left off the boards.
public class StatsModel : PublicListModel
{
    private const int PageSize = 25;
    private readonly History _history;
    private readonly UserPrefs _prefs;
    private readonly MapPictures _maps;

    public StatsModel(PublicData data, History history, UserPrefs prefs, MapPictures maps) : base(data)
    {
        _maps = maps;
        _history = history;
        _prefs = prefs;
    }

    public override (string Id, string Source, string List, string Label)[] Lists { get; } =
    {
        ("played", PanelSource, "played", "Most played"),
        ("week", PanelSource, "week", "This week"),
        ("newest", PanelSource, "newest", "Newest"),
        ("maps", PanelSource, "maps", "Maps"),
        ("bans", "simpleadmin", "bans", "Bans"),
        ("mutes", "simpleadmin", "mutes", "Mutes & gags")
    };

    public override string Path => "/stats";

    // The play-time boards switched off (Site settings, Features): only bans and mutes are left
    protected override bool PanelListsOn => FeatureOn("playtime");

    // The line under the title, for the board shown
    public string Note => Current.Id switch
    {
        "played" => "Hours played on all our servers, since the panel started counting.",
        "week" => "Hours played this week (from Monday).",
        "bans" or "mutes" => "From CS2-SimpleAdmin, shared by every server. Think a ban is wrong? Ask an admin on the server's Discord.",
        "maps" => "The maps played lately on all our servers, by time played.",
        _ => "The latest players to join our servers."
    };

    protected override DataPage? PanelList(string list, string search, int page)
    {
        if (list == "maps")
            return Maps(search, page);
        var players = _history.All().Where(p => !_prefs.IsHidden(p.SteamId));
        if (search.Length > 0)
            players = players.Where(p => p.SteamId == search || p.Names.Any(n => n.Contains(search, StringComparison.OrdinalIgnoreCase)));
        var rows = list switch
        {
            "played" => players.Select(p => (p, Value: _history.Seconds(p))).Where(x => x.Value > 0).OrderByDescending(x => x.Value).ToList(),
            "week" => players.Select(p => (p, Value: _history.WeekSeconds(p))).Where(x => x.Value > 0).OrderByDescending(x => x.Value).ToList(),
            "newest" => players.Select(p => (p, Value: 0L)).OrderByDescending(x => x.p.FirstSeen).ToList(),
            _ => null
        };
        if (rows == null)
            return null;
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
                ["place"] = hours ? ((page - 1) * PageSize + i + 1).ToString() : "",   // Newest is no ranking: its place column stays empty, so the boards line up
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
            Rows = rows.Skip((page - 1) * PageSize).Take(PageSize).Select((m, i) => new Dictionary<string, string?>
            {
                ["place"] = ((page - 1) * PageSize + i + 1).ToString(),
                ["map"] = m.Label.Length > 0 ? m.Label : m.Map,
                ["map.pic"] = _maps.UrlFor(m.Map),   // Its picture beside the name (the crosshair when there's none)
                ["hours"] = m.Seconds < 60 ? "<1 min" : Format.Hours(m.Seconds),
                ["plays"] = m.Plays.ToString("N0"),
                ["peak"] = m.Peak.ToString(),
                ["last"] = Format.Ago(m.Last)
            }).ToList(),
            Page = page,
            PageSize = PageSize,
            Total = rows.Count
        };
    }

    private static DataColumn Col(string key, string label, string kind = "text") => new() { Key = key, Label = label, Kind = kind };
}
