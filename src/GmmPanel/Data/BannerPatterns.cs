namespace GmmPanel.Data;

// Profile banners drawn by the page (site.css .pattern-<id>): no picture to upload or license, in the site's accent colour.
// A pick is saved as "pattern:<id>" beside the pictures' ids (UserPrefs.Banner)
public static class BannerPatterns
{
    public const string Prefix = "pattern:";
    public static readonly (string Id, string Name)[] All = { ("lines", "Lines"), ("grid", "Grid"), ("dots", "Dots"), ("contours", "Contours") };

    // The pattern's id when the pick is one, else null
    public static string? Find(string? pick) =>
        pick != null && pick.StartsWith(Prefix, StringComparison.Ordinal) && All.Any(p => p.Id == pick[Prefix.Length..]) ? pick[Prefix.Length..] : null;
}
