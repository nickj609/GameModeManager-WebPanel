namespace GmmPanel.Data;

// Profile banners drawn by the page (site.css .pattern-<id>): the plain gradient, or it with one of the site's patterns. Default
// is the one Site settings has, so the picker shows that one as Default and not twice.
// A pick is saved as "pattern:<id>" beside the pictures' ids (UserPrefs.Banner)
public static class BannerPatterns
{
    public const string Prefix = "pattern:";
    // Default picked on purpose: the site's banner, never the map they play most (that's only for an empty pick: none yet)
    public const string Default = "default";
    public static readonly (string Id, string Name)[] All = { ("gradient", "Gradient"), ("lines", "Lines"), ("grid", "Grid"), ("dots", "Dots") };

    // The one Default draws: the site's pattern (Site settings), the plain gradient when it has none
    public static string OfSite(string sitePattern) => All.Any(p => p.Id == sitePattern) ? sitePattern : "gradient";

    // The pattern's id when the pick is one, else null
    public static string? Find(string? pick) =>
        pick != null && pick.StartsWith(Prefix, StringComparison.Ordinal) && All.Any(p => p.Id == pick[Prefix.Length..]) ? pick[Prefix.Length..] : null;
}

// A map's wide picture as the banner (MapPictures.WideFor), saved as "map:<name>": one of the maps the servers run
public static class BannerMaps
{
    public const string Prefix = "map:";

    // The map's name when the pick is one, else null (MapPictures checks the name)
    public static string? Find(string? pick) =>
        pick != null && pick.StartsWith(Prefix, StringComparison.Ordinal) && pick.Length > Prefix.Length ? pick[Prefix.Length..] : null;

    // The maps the servers run (their modes' map groups) that have a wide picture, by name: (map, label, picture)
    public static List<(string Map, string Label, string Url)> Choices(IEnumerable<Protocol.StatusSnapshot> servers, MapPictures pictures)
    {
        var maps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Protocol.StatusSnapshot status in servers)
        {
            foreach (Protocol.NamedItem map in status.Maps.Append(status.Map))
                if (map.Name.Length > 0)
                    maps.TryAdd(map.Name, map.DisplayName.Length > 0 ? map.DisplayName : map.Name);
            foreach (string map in status.Modes.SelectMany(mode => mode.Maps))
                if (map.Length > 0)
                    maps.TryAdd(map, map);
        }
        return maps.Select(m => (Map: m.Key, Label: m.Value, Url: pictures.WideFor(m.Key)))
            .Where(m => m.Url != null).Select(m => (m.Map, m.Label, m.Url!))
            .OrderBy(m => m.Label, StringComparer.OrdinalIgnoreCase).Take(60).ToList();
    }
}
