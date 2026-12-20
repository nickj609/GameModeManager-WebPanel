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
