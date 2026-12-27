using System.Text;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.FileProviders;

namespace GmmPanel.Data;

// The owner's own name, address, heading and description for a page (Site settings, Pages). Empty keeps the built-in one
public sealed class PageName
{
    public string Label { get; set; } = "";
    public string Slug { get; set; } = "";   // "shop" for /shop, without the slash
    public string Title { get; set; } = "";  // The page's heading; empty is the name above, else the built-in heading
    public bool? Header { get; set; }        // Whether it's linked in the header and the footer; null is as built in
    public bool? Footer { get; set; }
    public bool NewTab { get; set; }         // Those links open it in a new tab
    public string About { get; set; } = "";  // The line under the heading and in link previews
    public string Banner { get; set; } = ""; // Across the top: "" none, "site" the Servers page's, "picture" its own (below), or a background picture's Id
    public string BannerPicture { get; set; } = "";   // data/branding/page-<id>-<random>.<type>
    public bool Background { get; set; }     // A panel over the site's background, like Stats, not a plain page (SitePages.TakesBackground)
}

// The pages an owner can name: the header's, then the ones linked elsewhere (footer, account menu). A page keeps its built-in address whatever the owner calls it: the panel's links use that one, and
// a browser that opens it goes to the owner's.
public static class SitePages
{
    public sealed record Entry(string Id, string Label, string Path, string Icon, string? Feature, bool Header = true, bool Footer = false);

    public static readonly Entry[] All =
    {
        new("servers", "Servers", "/", "list", null), new("stats", "Stats", "/stats", "stats", null), new("skins", "Skins", "/skins", "star", "skins"),
        new("store", "Store", "/store", "store", "store"), new("vip", "VIP", "/vip", "trophy", "vip"),
        new("missions", "Missions", "/missions", "check", "ranks"), new("modes", "Game modes", "/modes", "random", null, false),
        new("report", "Report", "/report", "flag", "reports", false, true), new("bans", "Bans", "/bans", "gavel", null), new("rules", "Rules", "/rules", "list", "rules", false, true),
        new("staff", "Staff", "/staff", "shield", "staff", false, true), new("privacy", "Privacy", "/privacy", "lock", null, false, true)
    };

    // The footer's help links, in this order on every page (WCAG 3.2.6, consistent help), each while its Footer setting is on
    // (LayoutModel.Helps)
    public static readonly string[] Help = { "rules", "report", "appeal", "staff" };

    // A link and no page of its own: appeals are on My profile. Its name and its place in the footer are set with the pages'
    public static readonly Entry Appeal = new("appeal", "Appeal", "/profile?tab=tickets", "appeal", "appeals", false, true);

    // What Site settings lists: every page, and Appeal after Report
    public static IEnumerable<Entry> Rows(PanelData data) => Of(data).SelectMany(p => p.Id == "report" ? new[] { p, Appeal } : [p]);

    public const int MaxSlug = 32;

    public static Entry Find(string id) => id == Appeal.Id ? Appeal : All.First(p => p.Id == id);

    // The panel's pages and then the owner's own (OwnPage), which are named like them and start in the header
    public static IEnumerable<Entry> Of(PanelData data) => data.OwnPages.Count == 0 ? All
        : All.Concat(data.OwnPages.Select(p => new Entry(p.Id, data.Pages.GetValueOrDefault(p.Id)?.Label is { Length: > 0 } label ? label : p.Id, "/pages/" + p.Id, "list", null)));

    public static readonly Entry New = new("new", "", "/pages/new", "list", null);   // The one Site settings' Add makes

    // The short text pages. The others either have a background already or fill the page with cards and pictures of their own
    public static bool TakesBackground(string id) => id is "rules" or "staff" || IsOwn(id);

    public static bool IsOwn(string id) => id.StartsWith(OwnPage.Prefix, StringComparison.Ordinal);

    // Whether search engines and the panel's own search may name a page. One of the owner's own that's in neither the header nor the
    // footer is for those who were given its address
    public static bool Listed(PanelData data, Entry entry) => !IsOwn(entry.Id) || InHeader(data, entry) || InFooter(data, entry);

    // In the reader's language, unless the owner named it
    public static string Label(PanelData data, string id, string? usual = null) => data.Pages.GetValueOrDefault(id)?.Label is { Length: > 0 } own ? own : IsOwn(id) ? id : Lang.T(usual ?? Find(id).Label);

    // The page's heading: the owner's, else the name they gave it, else the page's usual one (already translated)
    public static string Title(string id, string usual) => Own(id) is not { } own ? usual : own.Title.Length > 0 ? own.Title : own.Label.Length > 0 ? own.Label : usual;

    // An owner's may have links and bold (Markdown.Inline); a link preview shows its words only
    public static string About(string id, string usual = "") => Own(id) is { About.Length: > 0 } own ? own.About : usual;

    private static PageName? Own(string id) => ServerNames.Store?.Current.Pages.GetValueOrDefault(id);

    public static bool InHeader(PanelData data, Entry entry) => data.Pages.GetValueOrDefault(entry.Id)?.Header ?? entry.Header;
    public static bool InFooter(PanelData data, Entry entry) => data.Pages.GetValueOrDefault(entry.Id)?.Footer ?? entry.Footer;

    // The page an address of this site opens, by either of its names
    public static Entry? At(PanelData data, string url)
    {
        string first = url.StartsWith('/') ? "/" + url[1..].Split('/', '?', '#')[0].ToLowerInvariant() : "";
        string whole = url.Split('?', '#')[0].TrimEnd('/').ToLowerInvariant();   // An own page without an address of its own is at /pages/<id>
        return first.Length == 0 ? null : Of(data).FirstOrDefault(p => p.Path == first || Href(data, p.Id) == first || (IsOwn(p.Id) && p.Path == whole));
    }

    public static bool Here(Entry entry, string path) => path.Equals(entry.Path, StringComparison.OrdinalIgnoreCase)
        || (entry.Path.Length > 1 && path.StartsWith(entry.Path + "/", StringComparison.OrdinalIgnoreCase));

    // Whether an owner's link goes to the page that's open (its built-in path and its query)
    public static bool Opens(PanelData data, string url, string path, string query)
    {
        if (!url.StartsWith('/'))
            return false;
        string[] parts = url.Split('#')[0].Split('?', 2);
        bool page = At(data, url) is { } entry && parts[0].LastIndexOf('/') == 0 ? Here(entry, path) : path.TrimEnd('/').Equals(parts[0].TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        return page && (parts.Length == 1 || query.TrimStart('?') == parts[1]);
    }

    // Whether a page is there to open: its feature is on and it has something to show
    public static bool On(PanelData data, Entry entry) => (entry.Feature == null || Features.On(data, entry.Feature))
        && entry.Id switch { "vip" => Pages.VipModel.Offered(data), "rules" => data.Rules.Length > 0, "modes" => data.Site.HomeModes || (data.Site.HomeCommands && data.Site.HomeCommandsText.Length > 0), _ => !IsOwn(entry.Id) || data.OwnPages.Any(p => p.Id == entry.Id && p.Text.Length > 0) };

    // The same for an address, by either of a page's names; other sites and other addresses always are
    public static bool Offered(PanelData data, string url) => At(data, url) is not { } entry || On(data, entry);

    // A link to a page that's in the header already: no need for it twice
    public static bool Doubled(PanelData data, string url) => url.IndexOfAny(new[] { '?', '#' }) < 0 && url.LastIndexOf('/') == 0 && At(data, url) is { } entry && InHeader(data, entry);

    public static string Href(PanelData data, string id) => Address(data, id) is { Length: > 0 } slug ? "/" + slug : IsOwn(id) ? "/pages/" + id : Find(id).Path;

    // The address the owner gave a page, or "". One of the panel's own doesn't count (typed into panel.json, or the panel took it in
    // an update): the page stays at its built-in address, and what the panel has there still answers
    private static string Address(PanelData data, string id) => data.Pages.GetValueOrDefault(id)?.Slug is { Length: > 0 } slug && !Reserved.Contains(slug) ? slug : "";

    // The first part of every address the panel answers itself: its pages, everything else it maps, its folders of files and where
    // Steam sends people back to. Asked of the app as it starts (Program.cs), so a new one is in it by itself. A page of the owner's
    // comes before all of them (Route): one at Steam's return address would leave nobody able to sign in
    public static IReadOnlySet<string> Reserved { get; private set; } = new HashSet<string>();

    public static void Reserve(IEnumerable<EndpointDataSource> routes, IFileProvider files, params PathString[] others) =>
        Reserved = routes.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(route => (route.RoutePattern.PathSegments.FirstOrDefault()?.Parts.FirstOrDefault() as RoutePatternLiteralPart)?.Content)
            .Concat(files.GetDirectoryContents("/").Select(file => file.Name))   // "/", not "": built in, the files have no ""
            .Concat(others.Select(path => path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsSlug(string slug) => slug.Length is > 0 and <= MaxSlug && slug[0] != '-' && slug[^1] != '-' && slug.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    // The panel runs without culture data, so accents are taken off here
    private const string Accented = "àáâãäåāąçćčďèéêëēęěğģìíîïīıķłļñńňņòóôõöőøřśšşťùúûüūůűýźżž";
    private const string Plain    = "aaaaaaaacccdeeeeeeeggiiiiiikllnnnnooooooorssstuuuuuuuyzzz";

    // "Café & Shop" as "cafe-shop"; "" when nothing of it fits an address (Cyrillic, Chinese ...)
    public static string SlugOf(string label)
    {
        var slug = new StringBuilder();
        foreach (char letter in label.ToLowerInvariant())
        {
            int accent = Accented.IndexOf(letter);
            char c = accent >= 0 ? Plain[accent] : letter;
            if (char.IsAsciiLetterOrDigit(c))
                slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }
        string made = slug.ToString().Trim('-');
        return made.Length > MaxSlug ? made[..MaxSlug].Trim('-') : made;
    }

    // An address the panel or another renamed page has
    public static bool Taken(PanelData data, string id, string slug) => Reserved.Contains(slug) || data.Pages.Any(p => p.Key != id && p.Value.Slug == slug);

    // Before everything that looks at the path: the owner's address is the built-in page, and opening the built-in address
    // in the browser's bar or by a link goes to the owner's (never a script's request or a form)
    public static Task Route(HttpContext context, Func<Task> next)
    {
        PanelData data = context.RequestServices.GetRequiredService<PanelStore>().Current;
        foreach (string id in data.Pages.Keys)
        {
            string slug = Address(data, id);
            if (slug.Length == 0 || Of(data).FirstOrDefault(p => p.Id == id) is not { Path.Length: > 1 } entry)
                continue;
            if (context.Request.Path.StartsWithSegments("/" + slug, out PathString rest))
            {
                context.Request.Path = new PathString(entry.Path).Add(rest);
                break;
            }
            if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path.StartsWithSegments(entry.Path, out rest)
                && !context.Request.Headers.ContainsKey("HX-Request") && context.Request.Headers["Sec-Fetch-Dest"].ToString() is "" or "document")
            {
                // Always a page of this site: "/" and the owner's page name, never "//" or "/\\" (another site)
                string to = new PathString("/" + slug).Add(rest).ToUriComponent() + context.Request.QueryString;
                if (to.StartsWith('/') && !to.StartsWith("//") && !to.StartsWith("/\\"))
                    return Results.LocalRedirect(to).ExecuteAsync(context);   // LocalRedirect refuses anything off this site too
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }
        }
        return next();
    }
}
