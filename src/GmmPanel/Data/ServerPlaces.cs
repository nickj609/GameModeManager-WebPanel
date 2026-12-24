using GmmPanel.Commands;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Data;

// Where a server is and what it's like (Site settings, Servers): a region or country from a short list, shown as a text
// chip (no flags), and the owner's own tags. The server list filters by place once servers are in two or more, and shows
// the tags as chips. With one server none of it shows, as the list itself doesn't.
public static class ServerPlaces
{
    // Region: a translated name. Country: its ISO code, named in the reader's language by their browser (data-region, as
    // Player countries are), the English name until then
    public sealed record Place(string Id, string Label, bool Country);

    public static readonly Place[] All =
    {
        new("eu", "Europe", false), new("na", "North America", false), new("sa", "South America", false), new("asia", "Asia", false),
        new("oce", "Oceania", false), new("me", "Middle East", false), new("af", "Africa", false),
        new("DE", "Germany", true), new("FR", "France", true), new("GB", "United Kingdom", true), new("NL", "Netherlands", true),
        new("PL", "Poland", true), new("SE", "Sweden", true), new("FI", "Finland", true), new("ES", "Spain", true), new("RU", "Russia", true),
        new("UA", "Ukraine", true), new("TR", "Türkiye", true), new("US", "United States", true), new("CA", "Canada", true),
        new("BR", "Brazil", true), new("SG", "Singapore", true), new("JP", "Japan", true), new("AU", "Australia", true), new("ZA", "South Africa", true)
    };

    public const int MaxTags = 5, MaxTag = 20;

    public static Place? Find(string? id) => string.IsNullOrEmpty(id) ? null : All.FirstOrDefault(p => p.Id == id);

    // The name the page shows before the browser names a country: a region's in the page's language
    public static string Label(Place place) => place.Country ? place.Label : T(place.Label);

    // The places the servers are in, in the list's order; the filter shows once there are two or more
    public static List<Place> Used(IEnumerable<ServerEntry> servers)
    {
        var ids = servers.Select(s => s.Location).ToHashSet(StringComparer.Ordinal);
        return All.Where(p => ids.Contains(p.Id)).ToList();
    }

    // The server list's place filter: two or more servers in two or more places
    public static bool Filters(int servers, int places) => servers >= 2 && places >= 2;

    // Its modes as tabs over the list: six or more servers playing two or more modes
    public const int TabsFrom = 6;
    public static bool ModeTabs(int servers, int modes) => servers >= TabsFrom && modes >= 2;

    // Whether a server is in the place picked ("" = any)
    public static bool In(ServerEntry? server, string? place) => string.IsNullOrEmpty(place) || server?.Location == place;

    // Tags as typed (comma-separated): trimmed, no doubles in any case, up to MaxTags of MaxTag characters. The tags, or why not
    public static (List<string> Tags, string? Problem) Tags(string? typed)
    {
        var tags = new List<string>();
        foreach (string part in (typed ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string tag = string.Join(' ', part.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (CommandCatalog.TextProblem(tag, MaxTag, "A tag", allowEmpty: false) is string bad)
                return (tags, bad);
            if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                tags.Add(tag);
        }
        return tags.Count > MaxTags ? (tags, N(MaxTags, "Up to {0} tag.", "Up to {0} tags.")) : (tags, null);
    }
}
