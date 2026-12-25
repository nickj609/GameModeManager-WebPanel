namespace GmmPanel;

// The panel's own files (wwwroot): how long browsers keep them, and which are compressed
public static class StaticAssets
{
    // Changes with every build: the layout links the stylesheet and scripts with it (?v=), so browsers fetch the new ones
    // after an update
    public static readonly string Version = typeof(StaticAssets).Assembly.ManifestModule.ModuleVersionId.ToString("N")[..8];

    // An address with this build's version never shows anything else: kept a year, not even checked. So are the fonts and htmx,
    // which never change under their name (htmx's has its version; a new cut of a font gets a new name). Everything else an
    // hour; straight from the source folder (Development) nothing, so an edit shows on reload
    public static string CacheControl(PathString path, string? version, bool fromSource) =>
        fromSource ? "no-cache" : version == Version || path.StartsWithSegments("/fonts") || path.StartsWithSegments("/js") && path.Value!.Contains("/htmx-", StringComparison.Ordinal)
            ? "public, max-age=31536000, immutable" : "public, max-age=3600";

    // Compressed (gzip, else Brotli): the text files the panel ships. Never its pages, whose form token could be read
    // from their compressed size next to text from the address (BREACH): only addresses of a file are compressed (Program.cs)
    public static readonly string[] Compressed =
        { "text/css", "text/javascript", "application/javascript", "image/svg+xml", "application/json", "application/manifest+json" };

    public static bool IsFile(PathString path) => Path.HasExtension(path.Value);
}
