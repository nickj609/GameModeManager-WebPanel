using System.Security;
using System.Text;

namespace GmmPanel.Data;

// Search engines (Site settings, Features: off by default). On, and with the panel's public address set, the public pages
// (the server list, server pages, rules, VIP, missions, game modes, the stats boards, the owner's own) may be listed: they
// carry "index" and a canonical address, /sitemap.xml lists them and robots.txt points to it. Everything else stays noindex:
// profiles, the bans and mutes list, the staff page, sign in, an own page in neither the header nor the footer, staff pages
// and anything seen signed in. Off, or without an address, every page is noindex
// and robots.txt asks crawlers to stay away.
public static class SearchEngines
{
    public const string Feature = "search";
    public const int MaxUrl = 200;

    // The panel's public address as typed in Site settings (https://panel.example.gg), or null when none is set or it doesn't work
    public static string? PublicUrl(PanelData data) => Origin(data.PublicUrl);

    // Only an https origin with a dotted host: no path, query or login part, so every address built on it is this site's
    public static string? Origin(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxUrl)
            return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Contains('.')
            || uri.UserInfo.Length > 0 || uri.AbsolutePath.TrimEnd('/').Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            return null;
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    // Whether the owner lets search engines in: the switch on and an address to list
    public static bool On(PanelData data) => Features.On(data, Feature) && PublicUrl(data) != null;

    // A page's robots line: index only for a public page (it set ViewData["Index"]) seen signed out, with search engines on
    public static string Robots(PanelData data, bool publicPage, bool signedIn) =>
        publicPage && !signedIn && On(data) ? "index, follow" : "noindex, nofollow";

    // The address a public page is listed under: the owner's name for a built-in page (/shop for /store), and of a query only
    // the board shown on Stats. Null when search engines are off
    public static string? Canonical(PanelData data, string path, string? show = null)
    {
        if (!On(data))
            return null;
        string shown = SitePages.Of(data).FirstOrDefault(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } page ? SitePages.Href(data, page.Id) : path;
        if (path.Equals("/stats", StringComparison.OrdinalIgnoreCase))
            shown += show is { Length: > 0 and <= 20 } board && board.All(c => char.IsAsciiLetterLower(c)) ? "?show=" + board : "";
        return PublicUrl(data) + shown;
    }

    // The pages /sitemap.xml lists: the public ones that are there now, then each server's page. statsOn: Stats has a board
    // (play time on, or K4-System's ranks)
    public static List<string> Paths(PanelData data, bool statsOn)
    {
        var paths = new List<string> { "/" };
        if (statsOn)
            paths.Add(SitePages.Href(data, "stats"));
        foreach (string id in new[] { "rules", "vip", "missions", "modes" })
            if (SitePages.On(data, SitePages.Find(id)))
                paths.Add(SitePages.Href(data, id));
        paths.AddRange(SitePages.Of(data).Where(p => SitePages.IsOwn(p.Id) && SitePages.On(data, p) && SitePages.Listed(data, p)).Select(p => SitePages.Href(data, p.Id)));
        paths.AddRange(data.Servers.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => "/server/" + Uri.EscapeDataString(s.Name)));
        return paths;
    }

    // The sitemap (sitemaps.org), or null when search engines are off
    public static string? Sitemap(PanelData data, bool statsOn)
    {
        if (PublicUrl(data) is not { } root || !On(data))
            return null;
        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");
        foreach (string path in Paths(data, statsOn))
            xml.Append("  <url><loc>").Append(SecurityElement.Escape(root + path)).Append("</loc></url>\n");
        return xml.Append("</urlset>\n").ToString();
    }

    // robots.txt: off, every crawler is asked to stay away. On, the signed-in and staff areas are left out (they only lead to
    // the sign-in page), the rest may be crawled (profiles and bans say noindex themselves), and the sitemap is named. A line
    // here covers every address that starts with it, so a listed page whose own does (/store-news) gets a line letting it in:
    // the longest one counts
    public static readonly string[] Private =
    {
        "/signin", "/setup", "/site", "/profile", "/moderate", "/players/", "/servers/", "/tickets/", "/tasks", "/overview", "/audit",
        "/search", "/bell", "/widget/", "/denied", "/report", "/skins", "/store", "/status.json", "/connect/"
    };

    public static string Robots(PanelData data)
    {
        if (PublicUrl(data) is not { } root || !On(data))
            return "User-agent: *\nDisallow: /\n";
        var text = new StringBuilder("User-agent: *\n");
        var away = Private.Concat(new[] { "skins", "store", "report" }.Select(id => SitePages.Href(data, id))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string path in away)
            text.Append("Disallow: ").Append(path).Append('\n');
        foreach (string path in Paths(data, statsOn: true).Where(path => away.Any(start => path.StartsWith(start, StringComparison.OrdinalIgnoreCase))))
            text.Append("Allow: ").Append(path).Append('\n');
        return text.Append("Allow: /\n\nSitemap: ").Append(root).Append("/sitemap.xml\n").ToString();
    }
}
