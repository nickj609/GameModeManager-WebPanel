using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc.Rendering;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// What the layout (_Layout.cshtml) shows around every page, gathered once as it's drawn: who's looking and what they may do on
// the server their staff pages show, the pages in the bar, the menus and the footer, the staff sidebar, their Steam picture
// and today's missions. The servers are asked at once, and a page waits at most 2 s for one that's slow to answer (1.5 s for
// the picture and missions, which it can be drawn without).
// A new one for every page drawn (transient), so an error page drawn after a failed one doesn't show the failed one's
public sealed class LayoutModel
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly PanelStore _store;
    private readonly Backgrounds _backgrounds;
    private readonly AgentRegistry _registry;
    private readonly AccessService _rights;
    private readonly PublicData _public;
    private readonly SteamProfile _steam;
    private readonly Ranks _ranks;
    private readonly Vips _vips;
    private readonly Tickets _tickets;
    private readonly SiteTheme _theme;
    private readonly IAntiforgery _antiforgery;

    public LayoutModel(PanelStore store, Backgrounds backgrounds, AgentRegistry registry, AccessService rights, PublicData publicData, SteamProfile steam,
        Ranks ranks, Vips vips, Tickets tickets, SiteTheme theme, IAntiforgery antiforgery)
    {
        _store = store;
        _backgrounds = backgrounds;
        _registry = registry;
        _rights = rights;
        _public = publicData;
        _steam = steam;
        _ranks = ranks;
        _vips = vips;
        _tickets = tickets;
        _theme = theme;
        _antiforgery = antiforgery;
    }

    public PanelData Data { get; private set; } = new();
    // Who's looking: null for a visitor; a panel admin or a player (whose rights come from each server's admin flags)
    public PanelUser? Me { get; private set; }
    public string Token { get; private set; } = "";
    public string Path { get; private set; } = "/";
    public PageName? Banner { get; private set; }   // The page whose banner goes across the top (its Banner may be none); the Servers page draws its own
    public string Title { get; private set; } = "";   // As people read it: translated, or a name as its owner or the game gave it
    public bool Narrow { get; private set; }
    // The background, for pages that ask for one: "map" (the server's map), "pick" (the viewer's own, else the site's), "site" (the site's, whatever the viewer picked: a profile without its own) or "player" (the one a player picked for their profile). Others are plain
    public string? Scenery { get; private set; }
    public string BackgroundJson { get; private set; } = "[]";
    // A staff page draws the sidebar
    public bool StaffPage { get; private set; }
    // What the viewer may do on the server their staff pages show
    public Access Access { get; private set; } = Access.Visitor;

    // The pages: in the bar (main), and grouped in the menu. Their labels are translated here, as an owner's name for a page isn't
    public List<(string Href, string Label, string Icon, bool On)> Main { get; } = new();
    public List<(string Href, string Label, string Icon, bool On)> Community { get; } = new();
    public List<(string Href, string Label, string Icon, bool On)> Account { get; } = new();
    public List<(string Href, string Label, string Icon, bool On)> FootPages { get; private set; } = new();
    public string? AdminHref { get; private set; }   // Main's link to the staff pages, for those who have them
    // Help, in the footer of every page in the same place and order (WCAG 3.2.6): Rules, Report, Appeal and Staff, each while
    // it's there. Discord isn't one: it's already the footer's Community icon, in the same place on every page. External: opens
    // in a new tab
    public List<(string Href, string Label, bool External)> Help { get; private set; } = new();

    public static List<(string Href, string Label, bool External)> Helps(PanelData data)
    {
        var help = new List<(string, string, bool)>();
        if (SitePages.On(data, SitePages.Find("rules")))
            help.Add((SitePages.Href(data, "rules"), SitePages.Label(data, "rules"), false));
        if (Features.On(data, "reports"))
            help.Add((SitePages.Href(data, "report"), SitePages.Label(data, "report"), false));
        if (Features.On(data, "appeals"))
            help.Add(("/profile?tab=tickets", T("Appeal"), false));
        if (SitePages.On(data, SitePages.Find("staff")))
            help.Add((SitePages.Href(data, "staff"), SitePages.Label(data, "staff"), false));
        return help;
    }
    // The phone menu has those two elsewhere: Site settings with the Admin pages, My profile on the card at the top
    public (string Href, string Label, string Icon, bool On) SiteLink { get; private set; }
    // Site settings' categories are in the menu on every page, and on Site settings the page's title lists the open one's
    // sections, as on the staff pages: each opens its first section
    public List<IGrouping<string, SiteModel.Section>>? SiteCats { get; private set; }
    public List<(string Href, string Label, string Icon, bool On)> DrawerAccount { get; private set; } = new();
    // The servers they're staff on and the picked one's sections: the sidebar on Admin pages, and the phone menu's Admin list on every page
    public StaffSide? Side { get; private set; }
    // Their Steam picture (a link to Steam's own image server), and the community's links
    public string? Avatar { get; private set; }
    public List<LinkEntry> Links { get; private set; } = new();
    // A link to one of the panel's own pages goes when that page is switched off (Site settings, Features)
    public List<MenuLink> MenuLinks { get; private set; } = new();
    public string MenuName { get; private set; } = "";
    // Today's missions, while a server shares K4-System's ranks (read at most once a minute); rank, points, the SteamID, Steam
    // link and Discord name are on My profile
    public List<Ranks.Mission>? Missions { get; private set; }
    // Their K4 rank, for the account menu: null while ranks are off or they have none
    public Ranks.Standing? Standing { get; private set; }
    // Whether the menu shows it: while the owner has Rank badge on (Site settings, Features; off by default)
    public bool RankBadge { get; private set; }

    // For link previews (Discord, Steam chat, socials): the page's title and a line about it, a picture, and the accent as the
    // embed's colour. A page can set ViewData Description and Image (an https address); otherwise the line is who's playing.
    // ViewData Query: the part of the address after "?" that picks what the page shows (one mode of Game modes), which the
    // preview's address and the one search engines list it under keep
    public string ThemeName { get; private set; } = "";
    public string Origin { get; private set; } = "";
    public string Description { get; private set; } = "";
    public string? Image { get; private set; }
    public string Accent { get; private set; } = "";
    // Search engines (SearchEngines): "index, follow" on a public page (ViewData["Index"]) seen signed out while the owner lets
    // them in, with the address it's listed under; every other page "noindex, nofollow" and no canonical address
    public string Robots { get; private set; } = "noindex, nofollow";
    public string? Canonical { get; private set; }

    private HashSet<string> _newTabs = new();
    private string _query = "";

    public string? Target(string href) => _newTabs.Contains(href) ? "_blank" : null;
    public string? OnLink(MenuLink l) => SitePages.Opens(Data, l.Url, Path, _query) ? "on" : null;

    public async Task LoadAsync(ViewContext view)
    {
        HttpContext context = view.HttpContext;
        PanelData data = Data = _store.Current;
        RankBadge = Features.On(data, "rankbadge");
        PanelUser? me = Me = context.User.Identity?.IsAuthenticated == true ? PanelUser.From(context.User, _store) : null;
        Token = _antiforgery.GetAndStoreTokens(context).RequestToken ?? "";
        string path = Path = context.Request.Path.Value ?? "/";
        Narrow = view.ViewData["Narrow"] as bool? == true;
        SitePages.Entry? shown = SitePages.Of(data).FirstOrDefault(p => SitePages.Here(p, path));
        PageName? named = shown == null ? null : data.Pages.GetValueOrDefault(shown.Id);
        // The panel's own titles are translated. Names aren't, as the page shows them: the owner's for this page (SitePages.Title),
        // and a server's, a mode's, a player's or a loadout's (ViewData["TitleIsName"])
        string title = view.ViewData["Title"] as string ?? "Servers";
        Title = view.ViewData["TitleIsName"] is true || (named != null && (title == named.Title || title == named.Label)) ? title : T(title);
        // A small card (sign in, setup, report) has the site's, and so has a text page the owner gave one (Site settings, Pages)
        Scenery = view.ViewData["Scenery"] as string ?? (Narrow || (named is { Background: true } && SitePages.TakesBackground(shown!.Id)) ? "pick" : null);
        // CS2's menu scenes for everyone; the owner's other files for signed-in people, or everyone with Site settings' option
        var backgrounds = Scenery switch
        {
            null => new List<Background>(),
            "player" => view.ViewData["PlayerBackground"] is Background theirs ? new() { theirs } : new(),
            _ => Backgrounds.Drawn(n => T(n)).Concat(_backgrounds.Own()).ToList()
        };
        BackgroundJson = JsonSerializer.Serialize(backgrounds, WebJson);
        // Their picture and missions are asked for meanwhile: they don't wait for the servers' answers, and no page waits long for them
        Task extras = Task.Delay(Waiting.Extras);
        Task<string?> avatar = me == null ? Task.FromResult<string?>(null) : _steam.AvatarAsync(me.SteamId);
        Task<(Ranks.Standing? Standing, List<Ranks.Mission>? Missions)> missions = me == null || !_ranks.Ready ? Task.FromResult<(Ranks.Standing?, List<Ranks.Mission>?)>((null, null)) : MissionsAsync(me.SteamId);

        var mine = me == null ? new List<ServerEntry>() : data.Servers.Where(server => me.CanUse(server.Name)).ToList();
        // The server their staff pages show and what the viewer may do there, as the page found it
        string? selected = me == null ? null : Selection.Get(context, me, _store);
        // A staff page draws the sidebar, so it asks (every server of theirs at once); other pages read what's already known
        bool staffPage = StaffPage = view.ViewData["Staff"] as bool? == true && me != null;
        Dictionary<string, Access>? asked = staffPage ? await _rights.ForAllAsync(me, mine.Select(server => server.Name), quick: true) : null;
        // A server that wasn't asked (one picked before it was removed, or not theirs) reads what's cached
        Access Known(string? server) => asked != null && server != null && asked.TryGetValue(server, out var found) ? found : _rights.Cached(me, server);
        Access access = Known(selected);
        // Not staff on the server they last opened, but on another of these: that one, so a moderator of one server keeps their pages
        if (me != null && !access.IsStaff)
        {
            foreach (string other in mine.Select(server => server.Name).Where(name => name != selected))
            {
                Access there = Known(other);
                if (!there.IsStaff) continue;
                (selected, access) = (other, there);
                Selection.Set(context, other);
                break;
            }
        }
        Access = access;
        bool staff = access.IsStaff;
        bool onAdmin = path.EndsWith("/admin", StringComparison.OrdinalIgnoreCase);
        bool onServer = path.StartsWith("/servers/", StringComparison.OrdinalIgnoreCase);
        bool onModerate = path.StartsWith("/moderate", StringComparison.OrdinalIgnoreCase);
        bool bans = _public.Offers("simpleadmin", "bans");
        // Stats: the panel's own play-time boards, or K4-System's ranks; Bans: CS2-SimpleAdmin's bans and mutes
        bool stats = (data.Servers.Count > 0 && Features.On(data, "playtime")) || _ranks.Ready;
        // Switching keeps the page: Manage, Admin or Moderate of the other server; a ticket opens Moderate, for that server's lists
        string SwitchTo(string server) => onModerate || path.StartsWith("/tickets/", StringComparison.OrdinalIgnoreCase)
            ? $"/moderate?server={Uri.EscapeDataString(server)}"
            : onServer ? $"/servers/{Uri.EscapeDataString(server)}{(onAdmin ? "/admin" : "")}" : $"{path}?server={Uri.EscapeDataString(server)}";

        // The panel's pages, linked where the owner wants them (Site settings, Pages); Skins and Store are for people signed in, as
        // they're their own; Report is for players: staff handle reports on Moderate
        bool There(SitePages.Entry page) => page.Id switch { "stats" => stats, "bans" => bans, "report" => !staff && SitePages.On(data, page), "skins" or "store" => me != null && SitePages.On(data, page), _ => SitePages.On(data, page) };
        (string Href, string Label, string Icon, bool On) PageLink(SitePages.Entry page) => (SitePages.Href(data, page.Id),
            SitePages.Label(data, page.Id), page.Icon, SitePages.Here(page, path));
        var pages = SitePages.Of(data).Where(There).ToList();
        var inHeader = pages.Where(p => SitePages.InHeader(data, p)).ToList();
        Main.AddRange(inHeader.Where(p => p.Id == "servers").Select(PageLink));
        if (staff && selected != null)
        {
            // One link for every staff page: their sections are in the sidebar there
            AdminHref = StaffMenu.Home(access, selected);
            Main.Add((AdminHref, T("Admin"), "shield", staffPage));
        }
        Main.AddRange(inHeader.Where(p => p.Id != "servers").Select(PageLink));
        _newTabs = pages.Where(p => data.Pages.GetValueOrDefault(p.Id)?.NewTab == true).Select(p => SitePages.Href(data, p.Id)).ToHashSet();
        // The help links first, the same on every page and for everyone (Help); then the other pages the owner put in the footer
        Help = Helps(data);
        FootPages = pages.Where(p => SitePages.InFooter(data, p) && !SitePages.Help.Contains(p.Id)).Select(PageLink).ToList();
        if (me != null) Account.Add(("/profile", T("My profile"), "teamplayer", path.StartsWith("/profile")));
        // Players report from here; staff act on Moderate instead, so they don't get it
        if (me != null && !staff && !inHeader.Any(p => p.Id == "report") && Features.On(data, "reports")) Account.Add((SitePages.Href(data, "report"), SitePages.Label(data, "report"), "flag", path.StartsWith("/report")));
        if (me?.IsPanelAdmin == true)
        {
            Account.Add(("/site", T("Site settings"), "settings", path.StartsWith("/site") || path.StartsWith("/setup")));
        }
        SiteLink = Account.FirstOrDefault(link => link.Href == "/site");
        SiteCats = SiteLink.Href != null
            ? SiteModel.Sections.GroupBy(section => section.Group).ToList()
            : null;
        DrawerAccount = Account.Where(link => link.Href is not ("/site" or "/profile")).ToList();
        if (staffPage || (staff && me != null))
        {
            // Away from the staff pages only these are asked, as the server picked was read above
            asked ??= await _rights.ForAllAsync(me, mine.Select(server => server.Name).Where(name => name != selected), quick: true);
            var theirs = mine.Where(server => server.Name == selected || asked[server.Name].IsStaff).ToList();
            // Open appeals and reports counted: those for servers where they answer them (Tickets.Visible)
            Dictionary<string, Access> rightsAt = asked;
            Func<string, bool>? appealsFrom = me!.IsPanelAdmin ? null
                : server => (server == selected ? access : rightsAt.GetValueOrDefault(server))?.Has(PanelPermissions.Need("appeals")) == true;
            Func<string, bool>? reportsFrom = me!.IsPanelAdmin ? null
                : server => (server == selected ? access : rightsAt.GetValueOrDefault(server))?.Has(PanelPermissions.Need("reports")) == true;
            // Tasks for all servers: when they may run one on any of theirs (Tasks' own rule)
            bool runsTasks = theirs.Any(server => (server.Name == selected ? access : rightsAt.GetValueOrDefault(server.Name)) is { } at && TaskKinds.AnyAllowed(at, _registry.Get(server.Name).Status));
            Side = new StaffSide(new ServerChoices(theirs, selected, SwitchTo), StaffMenu.Groups(me!, access, selected == null ? null : _registry.Find(selected), _tickets, _vips.Through(me!, selected)?.Data, theirs.Count > 1, appealsFrom, runsTasks, reportsFrom), view.ViewData["StaffItem"] as string);
        }
        Avatar = await avatar.Within(extras);
        Links = data.Links;
        MenuLinks = data.MenuLinks.Where(l => SitePages.Offered(data, l.Url) && !SitePages.Doubled(data, l.Url)).ToList();
        _query = context.Request.QueryString.Value ?? "";
        MenuName = data.MenuName.Length > 0 ? data.MenuName : T("Community");
        (Standing, Missions) = await missions.Within(extras);

        ThemeName = SiteLook.ThemeOf(data.Site.Theme);
        Origin = $"{context.Request.Scheme}://{context.Request.Host}";
        var live = _registry.All().Where(v => v.Online && v.Status != null).ToList();
        Banner = shown is { Path: not "/" } ? named : null;
        Description = view.ViewData["Description"] as string ?? (shown != null && SitePages.About(shown.Id) is { Length: > 0 } about ? about : null)
            ?? (live.Count > 0 ? N(live.Count, "{1} on {0} server right now.", "{1} on {0} servers right now.", N(live.Sum(v => v.Status!.Players), "{0} player", "{0} players")) : T("Our game servers, bans, stats and more."));
        Image = view.ViewData["Image"] as string ?? (_theme.LogoUrl is { } logo && !_theme.LogoIsSvg ? Origin + logo : null);
        Accent = SiteLook.IsColour(data.Site.Accent) ? data.Site.Accent : "#d4801a";
        bool listed = view.ViewData["Index"] as bool? == true && context.Response.StatusCode == StatusCodes.Status200OK;
        Robots = SearchEngines.Robots(data, listed, me != null);
        Canonical = Robots.StartsWith("index") ? SearchEngines.Canonical(data, path, context.Request.Query["show"]) + view.ViewData["Query"] : null;
    }

    private async Task<(Ranks.Standing? Standing, List<Ranks.Mission>? Missions)> MissionsAsync(string steamId)
    {
        var standing = await _ranks.OfAsync(steamId);
        return (standing, standing is { HasMissions: true } ? await _ranks.MissionsAsync(steamId) : null);
    }
}
