using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GmmPanel.Data;

// The site look (panel.json "Site") as a stylesheet, /theme.css, loaded after site.css by every page. A stylesheet from the
// panel itself, so the CSP (no inline styles) is kept. The logo picture lives in data/branding.
public sealed class SiteTheme
{
    public const int MaxLogoBytes = 512 * 1024;
    private readonly PanelStore _store;

    public SiteTheme(PanelStore store)
    {
        _store = store;
        Folder = Path.Combine(store.DataDirectory, "branding");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }
    public SiteLook Look => _store.Current.Site;

    public string Name => Look.Name.Length > 0 ? Look.Name : "GameModeManager Panel";
    // The community's name as people see it: the site name, else the built-in logo's (the dashboard's eyebrow, the footer)
    public string Brand => Look.Name.Length > 0 ? Look.Name : "Example.gg";

    // Changes whenever the look does, or the panel is updated (the stylesheet's code may have changed), so browsers fetch
    // the new stylesheet and logo
    private static readonly string Build = typeof(SiteTheme).Assembly.ManifestModule.ModuleVersionId.ToString("N");
    public string Version
    {
        get
        {
            // Asked for several times a page. Settings that are saved or reread are another object (PanelStore); a picture
            // replaced by hand in data/branding shows within Recheck
            PanelData now = _store.Current;
            if (_known is { } known && ReferenceEquals(known.Of, now) && Stopwatch.GetElapsedTime(known.At) < Recheck)
                return known.Version;
            string version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                System.Text.Json.JsonSerializer.Serialize(now.Site) + string.Join(",", now.Links.Select(l => l.Color)) + LogoStamp() + Build)))[..10].ToLowerInvariant();
            _known = new Known(now, Stopwatch.GetTimestamp(), version);
            return version;
        }
    }

    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(10);
    private sealed record Known(PanelData Of, long At, string Version);
    private volatile Known? _known;

    // A site name that reads as a domain ("Example.gg") splits into the name and its ending, which the logo and footer show in
    // the accent colour, like the built-in logo's ".io"; any other name has no ending
    public static (string Name, string? Ending) Domain(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 && name.Length - dot is >= 3 and <= 7 && !name.Contains(' ') && name[(dot + 1)..].All(char.IsLetter)
            ? (name[..dot], name[dot..]) : (name, null);
    }

    // About how wide a name is in the title font, as a multiple of the letters' size: on one line, and the longer of two as
    // even as its spaces allow
    private static (double Line, double Half) NameWidth(string name, bool condensed)
    {
        int half = name.Length;
        for (int at = name.IndexOf(' '); at >= 0; at = name.IndexOf(' ', at + 1))
            half = Math.Min(half, Math.Max(at, name.Length - at - 1));
        double letter = condensed ? 0.56 : 0.7;
        return (name.Length * letter, half * letter);
    }

    // The site's pictures in data/branding: the logo (header, and footer unless it has its own), the footer logo and the favicon
    public string? LogoUrl => Url(Look.Logo);
    public string? FooterLogoUrl => Url(Look.FooterLogo);
    public string? FaviconUrl => Url(Look.Favicon);
    public string? HomeBannerUrl => Url(Look.HomeBannerPicture);
    public Microsoft.AspNetCore.Html.HtmlString? HomeBannerSvg(string prefix) => Svg(Look.HomeBannerPicture, prefix);
    // A page's own banner picture (Site settings, Pages), when that's what it shows
    public string? PageBannerUrl(PageName page) => page.Banner == "picture" ? Url(page.BannerPicture) : null;
    public Microsoft.AspNetCore.Html.HtmlString? PageBannerSvg(PageName page, string prefix) => page.Banner == "picture" ? Svg(page.BannerPicture, prefix) : null;
    public bool LogoIsSvg => IsSvg(Look.Logo);
    public bool FooterLogoIsSvg => IsSvg(Look.FooterLogo);

    // An SVG logo is drawn inside the page so it takes the theme's colours (SvgLogo); null for a picture or none. Each place
    // it's drawn gets its own id prefix.
    public Microsoft.AspNetCore.Html.HtmlString? LogoSvg(string prefix) => Svg(Look.Logo, prefix);
    public Microsoft.AspNetCore.Html.HtmlString? FooterLogoSvg(string prefix) => Svg(Look.FooterLogo, prefix);

    // The files a request may fetch from /branding
    public bool Serves(string file) => file.Length > 0 && (file == Look.Logo || file == Look.FooterLogo || file == Look.Favicon || file == Look.HomeBannerPicture || _store.Current.Pages.Values.Any(p => p.BannerPicture == file));

    // theme.css's own: by its contents, as browsers keep it for a year and live reload changes it without a new build
    public string CssVersion => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Css())))[..10].ToLowerInvariant();

    private string? Url(string file) => Exists(file) ? $"/branding/{file}?v={Version}" : null;
    private bool Exists(string file) => file.Length > 0 && File.Exists(Path.Combine(Folder, file));
    private bool IsSvg(string file) => file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && Exists(file);

    private readonly Dictionary<string, (string Version, string Markup)> _svg = new();
    private Microsoft.AspNetCore.Html.HtmlString? Svg(string file, string prefix)
    {
        if (!IsSvg(file))
            return null;
        string version = Version;
        lock (_svg)
        {
            if (!_svg.TryGetValue(file, out var cached) || cached.Version != version)
                _svg[file] = cached = (version, File.ReadAllText(Path.Combine(Folder, file)));
            return new Microsoft.AspNetCore.Html.HtmlString(SvgLogo.WithIds(cached.Markup, prefix));
        }
    }

    private string LogoStamp() => string.Concat(new[] { Look.Logo, Look.FooterLogo, Look.Favicon, Look.HomeBannerPicture }.Concat(_store.Current.Pages.Values.Select(p => p.BannerPicture)).Where(Exists)
        .Select(f => File.GetLastWriteTimeUtc(Path.Combine(Folder, f)).Ticks.ToString()));

    public string Css()
    {
        SiteLook look = Look;
        var css = new StringBuilder("/* The site look, from Site settings */\n:root {\n");
        // A colour saved before the readability check (SiteLook.ColourProblem) that fails it is left out: the default shows
        bool Use(string field, string value) => SiteLook.IsColour(value) && SiteLook.ColourProblem(field, value) == null;
        if (Use("warn", look.Warn))
            css.Append($"\t--warn: {look.Warn};\n");
        if (Use("accent", look.Accent))
            css.Append($"\t--accent: {look.Accent};\n");
        // What follows from the accent: text on it, its hover and its readable shades, per theme below
        string accent = Use("accent", look.Accent) ? look.Accent : SiteLook.DefaultAccent;
        css.Append($"\t--mark-dark: {SiteLook.Mark(accent, light: false)};\n");   // On what is dark in both themes
        int radius = Math.Clamp(look.Radius, 0, 16);
        if (radius != 8)
            css.Append($"\t--radius: {radius}px;\n");
        // How dark the backdrop is
        css.Append($"\t--dim: {(Math.Clamp(look.Dim, 0, 100) / 100.0).ToString("0.00", CultureInfo.InvariantCulture)};\n");
        // Header and footer opacity: below 100% they blur what scrolls behind (site.css); over a backdrop they stay solid
        int opacity = Math.Clamp(look.BarsOpacity, 70, 100);
        if (opacity < 100)
            css.Append($"\t--bar-alpha: {(opacity / 100.0).ToString("0.00", CultureInfo.InvariantCulture)};\n\t--bar-blur: blur(12px);\n");
        // Panel opacity: the page's panel over a background; below 100% it blurs what's behind (site.css)
        int pageOpacity = Math.Clamp(look.PageOpacity, 70, 100);
        css.Append($"\t--frame-alpha: {(pageOpacity / 100.0).ToString("0.00", CultureInfo.InvariantCulture)};\n");
        if (pageOpacity == 100)
            css.Append("\t--frame-blur: none;\n");
        // Titles' font: the bundled Barlow, or the device's own font for titles and text alike
        css.Append(SiteLook.FontOf(look.Font) switch
        {
            "barlow" => "\t--font-title: \"Barlow\", \"Segoe UI\", system-ui, sans-serif;\n",
            "system" => "\t--font: system-ui, \"Segoe UI\", Roboto, sans-serif;\n\t--font-title: system-ui, \"Segoe UI\", Roboto, sans-serif;\n",
            "rounded" => "\t--font-title: ui-rounded, \"SF Pro Rounded\", \"Nunito\", \"Barlow\", system-ui, sans-serif;\n",
            _ => ""
        });
        int logo = look.LogoSize;
        if (logo != 31)
            css.Append($"\t--logo-h: {logo}px;\n");
        // The banner's name follows how wide it is, on one line and on two (.hb-name)
        var (line, half) = NameWidth(Brand, SiteLook.FontOf(look.Font) == "condensed");
        css.Append(CultureInfo.InvariantCulture, $"\t--name-line: {line:0.##};\n\t--name-half: {half:0.##};\n");
        // The surface is the dark look's colour; the light look keeps its own pale greys with a faint tint of it (its dark text
        // stays readable), so a site's colour shows in both
        string surface = Use("surface", look.SurfaceColour) ? look.SurfaceColour : "";
        css.Append("}\n:root[data-theme=\"light\"] {\n" + Shades(accent, SiteLook.LightSurface, false, 0, 0));   // Light: the accent itself when it's dark enough, darker only as far as it must be
        if (Use("barslight", look.BarsLight))
            css.Append($"\t--bar: {look.BarsLight};\n");
        if (surface.Length > 0)
        {
            string panelTint = SiteLook.Tint("#f6f7fa", surface, 0.6), popTint = SiteLook.Tint("#f0f1f5", surface, 0.6);
            css.Append($"\t--page-solid: {SiteLook.Tint("#fbfbfd", surface, 0.4)};\n\t--page-panel: {panelTint};\n"
                + $"\t--pop-top: {popTint}fa;\n\t--pop-low: {popTint}fa;\n\t--menu-card: {popTint};\n");
        }
        css.Append("}\n:root:not([data-theme=\"light\"]) {\n" + Shades(accent, SiteLook.DarkSurface, true, 0.32, 0.12));
        if (Use("bars", look.Bars))
            css.Append($"\t--bar: rgb({Rgb(look.Bars)});\n");
        if (surface.Length > 0)
            css.Append($"\t--page-panel: {surface};\n\t--page-solid: {surface};\n"
                // Menus, the drawer, toasts, the bell and dialogs: nearly solid, so the colour is toned down towards a neutral
                // dark grey to look like the see-through body does over the dark backdrop (a solid navy reads far bluer)
                + $"\t--pop-top: rgb({Toned(surface, 22, 0.55)} / 0.97);\n\t--pop-low: rgb({Toned(surface, 11, 0.55)} / 0.98);\n");
        if (Use("page", look.Page))
            css.Append($"\t--bg-top: {look.Page};\n");
        css.Append("}\n");

        double strength = Math.Clamp(look.PatternStrength, 1, 20) / 100.0;
        string ink = $"rgb(var(--ink) / {strength.ToString("0.00", CultureInfo.InvariantCulture)})";
        css.Append($":root {{ --pattern-ink: {ink}; }}\n");   // Whatever the pattern, so profile banner patterns match its strength (site.css)
        string? pattern = look.Pattern switch
        {
            "dots" => $"radial-gradient({ink} 1px, transparent 1.6px) 0 0 / 14px 14px",
            "grid" => $"linear-gradient({ink} 1px, transparent 1px) 0 0 / 24px 24px, linear-gradient(90deg, {ink} 1px, transparent 1px) 0 0 / 24px 24px",
            "lines" => $"repeating-linear-gradient(135deg, {ink} 0 1px, transparent 1px 12px)",
            _ => null
        };
        // Community links with their own colour (Site settings); the rest use the accent (site.css)
        var links = _store.Current.Links;
        for (int i = 0; i < links.Count; i++)
            if (SiteLook.IsColour(links[i].Color))
                css.Append($".link-{i} {{ color: {links[i].Color} !important; }}\n");
        // Not on a phone, where the panel fills the screen with no background beside it (site.css drops the side bars there too).
        // In site.css's own layers, so its rules for these weigh against them as before (a rule outside every layer beats them all).
        // On big surfaces only (the frame, VIP's tiers, banners): item cards stay plain, so the item is what you see
        if (pattern != null)
            css.Append($":root {{ --pattern: {pattern},; }}\n@layer pages {{ .tier {{ background: {pattern}, var(--tier-card); }} }}\n").Append($"@layer layout {{\n.frame, .site-top, .site-foot {{ background-image: none; }}\n@media (min-width: 641px) {{ .frame {{ background: {pattern}, var(--frame-fill); }} }}\n}}\n");
        return css.ToString();
    }

    // The accent as words, as an icon, as the keyboard's outline and as a mark (a bar, a line), readable on that theme's
    // surfaces. On light the words get a little more, since tiles there are darker than the surface
    private static string Shades(string accent, string surface, bool lighter, double text, double icon) =>
        // Every icon: halfway between the accent's quieter shade and its text shade, so none look too dark or too light
        $"\t--accent-text: {SiteLook.Shade(accent, surface, lighter ? 4.5 : 5, lighter, text)};\n\t--icon: color-mix(in srgb, {SiteLook.Shade(accent, surface, lighter ? 3 : 3.5, lighter, icon)}, {SiteLook.Shade(accent, surface, lighter ? 4.5 : 5, lighter, text)});\n"
        + $"\t--focus: {SiteLook.Shade(accent, surface, 3, lighter, 0)};\n\t--mark: {SiteLook.Mark(accent, light: !lighter)};\n"
        + $"\t--on-accent: {SiteLook.OnAccent(accent, light: !lighter)};\n\t--accent-hover: {SiteLook.AccentHover(accent, light: !lighter)};\n";

    // "r g b" for rgb(), darkened by a factor (the panel's lower half)
    private static string Rgb(string hex, double factor = 1.0)
    {
        int r = Convert.ToInt32(hex[1..3], 16), g = Convert.ToInt32(hex[3..5], 16), b = Convert.ToInt32(hex[5..7], 16);
        int Scale(int c) => Math.Clamp((int)(c * factor), 0, 255);
        return $"{Scale(r)} {Scale(g)} {Scale(b)}";
    }

    // A colour mixed with a neutral grey of the given level: share is how much of the colour stays (0 to 1)
    private static string Toned(string hex, int grey, double share)
    {
        int r = Convert.ToInt32(hex[1..3], 16), g = Convert.ToInt32(hex[3..5], 16), b = Convert.ToInt32(hex[5..7], 16);
        int Mix(int c) => Math.Clamp((int)Math.Round(c * share + grey * (1 - share)), 0, 255);
        return $"{Mix(r)} {Mix(g)} {Mix(b)}";
    }

    // A logo picture: PNG, JPEG or WebP only (an SVG can carry script), checked by its first bytes, up to 512 KB
    // A favicon can also be an .ico
    public static bool IsIcon(byte[] bytes) => bytes.Length > 6 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 1 && bytes[3] == 0;

    public static string? PictureType(byte[] bytes) =>
        bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 ? ".png"
        : bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF ? ".jpg"
        : bytes.Length > 12 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP" ? ".webp"
        : null;

    public static string ContentType(string file) => Path.GetExtension(file) switch { ".png" => "image/png", ".jpg" => "image/jpeg", ".webp" => "image/webp", ".svg" => "image/svg+xml", ".ico" => "image/x-icon", _ => "application/octet-stream" };
}
