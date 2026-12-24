using System.Buffers.Binary;
using System.Text.Json;
using GmmPanel.Data;

namespace GmmPanel;

// The web app manifest: what a phone shows when the panel is added to its home screen. The site's name, a short one under the
// icon, its accent for the title bar, and its own icon: a square PNG favicon or logo (the size read from the file), else an
// SVG favicon, else the panel's crosshair
public static class WebManifest
{
    public const string DefaultShortName = "GMM Panel";

    public static string Json(SiteTheme theme)
    {
        SiteLook look = theme.Look;
        string accent = SiteLook.IsColour(look.Accent) && SiteLook.ColourProblem("accent", look.Accent) == null ? look.Accent : SiteLook.DefaultAccent;
        // The splash screen while it opens: the page's colour (white for a light-only site), as site.css draws it
        string background = look.Theme == "light" ? "#ffffff" : look.SurfaceColour.Length > 0 ? look.SurfaceColour : "#111113";
        var manifest = new
        {
            name = theme.Name,
            short_name = ShortName(look.Name),
            start_url = "/",
            scope = "/",
            display = "standalone",
            background_color = background,
            theme_color = accent,
            icons = Icons(theme)
        };
        return JsonSerializer.Serialize(manifest);
    }

    // Home screens fit about 12 characters under the icon: the site name if it fits, else its name without the domain's
    // ending ("Example" for "Example.gg"), else the name for the device to cut
    public static string ShortName(string name)
    {
        if (name.Length == 0)
            return DefaultShortName;
        if (name.Length <= 12)
            return name;
        string bare = SiteTheme.Domain(name).Name;
        return bare.Length <= 12 ? bare : name;
    }

    public static List<Dictionary<string, string>> Icons(SiteTheme theme)
    {
        var icons = new List<Dictionary<string, string>>();
        foreach (string file in new[] { theme.Look.Favicon, theme.Look.Logo }.Distinct())
            if (SquarePng(theme, file) is { } size && Url(theme, file) is { } url)
                icons.Add(new() { ["src"] = url, ["sizes"] = $"{size}x{size}", ["type"] = "image/png", ["purpose"] = "any" });
        if (icons.Count > 0)
            return icons;
        if (theme.Look.Favicon.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && theme.FaviconUrl is { } svg)
            return new() { new() { ["src"] = svg, ["sizes"] = "any", ["type"] = "image/svg+xml", ["purpose"] = "any" } };
        return new() { new() { ["src"] = $"/img/favicon.svg?v={StaticAssets.Version}", ["sizes"] = "any", ["type"] = "image/svg+xml", ["purpose"] = "any" } };
    }

    // The picture for an iPhone's home screen (apple-touch-icon): a square PNG of the site's, or none, and it takes a
    // screenshot of the page
    public static string? TouchIcon(SiteTheme theme) =>
        new[] { theme.Look.Favicon, theme.Look.Logo }.Where(file => SquarePng(theme, file) is >= 120).Select(file => Url(theme, file)).FirstOrDefault(url => url != null);

    private static string? Url(SiteTheme theme, string file) =>
        file == theme.Look.Favicon ? theme.FaviconUrl : file == theme.Look.Logo ? theme.LogoUrl : null;

    // A PNG's side when it's square, from its header (the width and height follow the signature and IHDR's length and type)
    public static int? SquarePng(SiteTheme theme, string file)
    {
        if (file.Length == 0 || !file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(theme.Folder, file));
            var header = new byte[24];
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || SiteTheme.PictureType(header) != ".png")
                return null;
            int width = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16)), height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20));
            return width == height && width > 0 ? width : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
