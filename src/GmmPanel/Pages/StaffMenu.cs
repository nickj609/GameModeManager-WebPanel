using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Pages;

// Every staff section someone may use on one server, grouped as the sidebar shows them (_StaffSide). The pages ask the same
// rules, so the sidebar never shows a section its page leaves out. Links only: every command is checked again when it's sent.
public static class StaffMenu
{
    // Id is the section's name on its page (its pane); Href ends in it, so a section has its own address
    public sealed record Item(string Id, string Label, string Icon, string Href, int Open = 0, string Also = "", List<Item>? Parts = null);   // Also: other sections this link stands for (tabs on its page). Parts: a pair's own two links, for the narrow-window picker
    public sealed record Group(string Label, List<Item> Items, bool Everywhere = false);   // No label: its links stand on their own. Everywhere: covers all the servers, not the chosen one.

    private static readonly (string Id, string Label, string Icon)[] Game =
    {
        ("maps", "Maps", "random"), ("modes", "Modes", "trophy"), ("settings", "Settings", "check"), ("rounds", "Rounds", "replay"),
        ("actions", "Actions", "fast"), ("rotation", "Rotation", "refresh"), ("matchzy", "MatchZy", "star")
    };

    private static readonly (string Id, string Label, string Icon)[] Server =
    {
        ("server", "Server", "settings"), ("plugins", "Plugins", "plugins"), ("console", "Console", "terminal")
    };

    // Each section needs the flag its in-game page needs (GameModeManager's admin menus); a section with rows of their own
    // (settings, actions) shows when any of its rows is allowed
    public static bool Allowed(string pane, Access a, StatusSnapshot? s) => pane switch
    {
        "maps" or "modes" => a.Has(PanelPermissions.Need("maps")),
        "settings" => s != null && (s.Settings.Any(x => a.Has(x.Flag)) || s.ValueSettings.Any(x => a.Has(x.Flag))),
        "rounds" => s != null && a.Has(s.Rounds.Flag),
        "actions" => s != null && (s.Actions.Count == 0 ? a.Has(Flags.Cvar) : s.Actions.Any(x => a.Has(x.Flag))),
        "warmup" or "rotation" or "server" or "matchzy" or "console" => a.Has(PanelPermissions.Need(pane)),
        "plugins" => a.CanAdminister,
        _ => true
    };

    // The groups with something in them: the chosen server's, then those that cover every server. A server that never
    // reported has its Overview (which says how to connect it) but no Game or Server sections to open. runsTasks: they may run tasks
    // on one of their servers (null: as on this one)
    public static List<Group> Groups(PanelUser me, Access a, ServerView? view, Tickets tickets, DataSource? vips, bool several = false, Func<string, bool>? appealsFrom = null, bool? runsTasks = null, Func<string, bool>? reportsFrom = null)
    {
        var groups = new List<Group>();
        StatusSnapshot? s = view?.Status;
        // The panel's own lists and VIPs cover every server; the rest are read from the chosen one
        var lists = (view != null && a.IsStaff ? ModerateModel.ShownTo(a, ModerateModel.SourcesOf(view, vips)) : Enumerable.Empty<ModerateModel.Tab>()).ToLookup(tab => tab.Everywhere);
        // On its own at the top, without a heading: the overview, with the server's own sections as tabs on it
        bool auditTab = !several && me.IsPanelAdmin;
        if (view != null && Tabs(a, view, auditTab) is { Count: > 0 } tabs)
            groups.Add(new("", new() { tabs[0] with { Also = string.Join(' ', tabs.Skip(1).Select(tab => tab.Id)) } }));
        else if (auditTab)   // No server yet
            groups.Add(new("", new() { Audit }));
        List<Item>? game = null;
        if (view != null && a.CanManage && s != null)
        {
            string manage = $"/servers/{Uri.EscapeDataString(view.Name)}";
            game = Game.Where(x => Allowed(x.Id, a, s) && (x.Id != "matchzy" || s.MatchZy != null))
                .Select(x => new Item(x.Id, x.Label, x.Icon, $"{manage}#{x.Id}")).ToList();
        }
        // With one server there is no overview of them all to hold the tasks: they're the last of
        // the game's sections (a link under the overview when those aren't shown)
        if (!several && TaskKinds.AnyAllowed(a, s))
        {
            var tasks = new Item("tasks", "Tasks", "timer", "/tasks");
            if (game != null)
                game.Add(tasks);
            else
                groups.Add(new("", new() { tasks }));
        }
        if (game != null)
            groups.Add(new("Game", game));
        // The server's admin lists are with its moderation
        List<Group> Grouped(bool everywhere) => lists[everywhere].GroupBy(tab => tab.Group == "Admins" ? "Moderation" : tab.Group)
            .Select(g => new Group(g.Key, Paired(g.ToList(), tickets, me.Self, appealsFrom, reportsFrom), everywhere)).ToList();
        groups.AddRange(Grouped(false));
        // The same for all of them: the dashboard (all their servers at a glance, with the tasks and the audit log as tabs,
        // _AllServersTabs), then the players, with appeals and reports last, the one link with a count of what's waiting
        if (several)
        {
            var tabbed = new List<string>();
            if (runsTasks ?? TaskKinds.AnyAllowed(a, s))
                tabbed.Add("tasks");
            if (me.IsPanelAdmin)
                tabbed.Add(Audit.Id);
            groups.Add(new("", new() { new("all", "Dashboard", "server", "/overview", Also: string.Join(' ', tabbed)) }, true));
        }
        groups.AddRange(Grouped(true));
        return groups.Where(g => g.Items.Count > 0).ToList();
    }

    // Two lists that share one link, with tabs on their page (Moderate)
    private static readonly (string First, string Second, string Label)[] Pairs = { ("appeals", "reports", "Appeals & reports"), ("admins", "groups", "Server admins") };

    // The tabs above a list that shares its link, for those shown; none when it's on its own
    public static List<Item> PairOf(string id, IEnumerable<ModerateModel.Tab> shown, Tickets tickets, string? self, Func<string, bool>? appealsFrom = null, Func<string, bool>? reportsFrom = null)
    {
        var pair = Pairs.FirstOrDefault(p => p.First == id || p.Second == id);
        var tabs = shown.Where(tab => tab.Id == pair.First || tab.Id == pair.Second).Select(tab => Link(tab, tickets, self, appealsFrom, reportsFrom)).ToList();
        return tabs.Count > 1 ? tabs : new List<Item>();
    }

    private static Item Link(ModerateModel.Tab tab, Tickets tickets, string? self, Func<string, bool>? appealsFrom, Func<string, bool>? reportsFrom) => new(tab.Id, tab.Label, tab.Icon, $"/moderate#{tab.Id}", OpenCount(tickets, tab.Id, self, appealsFrom, reportsFrom));

    // The lists' links, a pair as one: it opens the list with something waiting, else the first
    private static List<Item> Paired(List<ModerateModel.Tab> tabs, Tickets tickets, string? self, Func<string, bool>? appealsFrom, Func<string, bool>? reportsFrom)
    {
        var items = new List<Item>();
        foreach (ModerateModel.Tab tab in tabs)
        {
            var pair = PairOf(tab.Id, tabs, tickets, self, appealsFrom, reportsFrom);
            if (pair.Count == 0)
                items.Add(Link(tab, tickets, self, appealsFrom, reportsFrom));
            else if (pair[0].Id == tab.Id)
            {
                Item opens = pair[0].Open == 0 && pair[1].Open > 0 ? pair[1] : pair[0];
                items.Add(opens with { Label = Pairs.First(p => p.First == tab.Id).Label, Icon = tab.Icon, Open = pair.Sum(x => x.Open), Also = pair.First(x => x != opens).Id, Parts = pair });
            }
        }
        return items;
    }

    // Panel admins read the audit log as a tab: of the server's overview with one server, else of the dashboard (_AllServersTabs)
    private static readonly Item Audit = new("audit", "Audit log", "feather", "/audit");
    public static bool AuditIsTab(PanelUser? me) => me?.IsPanelAdmin == true && ServerNames.Store?.Current.Servers.Count == 1;

    // The tabs across the top of the overview and the server's own sections: what's on with the hostname and team names,
    // then plugins and the console, which are a page of their own. Without an overview, the hostname has a tab instead. Last, with
    // one server, the audit log
    public static List<Item> Tabs(Access a, ServerView view, bool audit = false)
    {
        string page = $"/servers/{Uri.EscapeDataString(view.Name)}";
        var tabs = new List<Item>();
        if (a.CanManage)
            tabs.Add(new("overview", "Overview", "list", $"{page}#overview"));
        if (view.Status != null && a.CanAdminister)   // Never reported: only the overview, which says how to connect it
            tabs.AddRange(Server.Where(x => Allowed(x.Id, a, view.Status) && (x.Id != "server" || !a.CanManage)).Select(x => new Item(x.Id, x.Label, x.Icon, $"{page}/admin#{x.Id}")));
        if (audit)
            tabs.Add(Audit);
        return tabs;
    }

    // Open appeals and reports, beside their names
    // Open appeals and reports: those the viewer may answer (appealsFrom, reportsFrom: the servers where they have that flag; null, every server)
    private static int OpenCount(Tickets tickets, string tab, string? self, Func<string, bool>? appealsFrom, Func<string, bool>? reportsFrom) => tab switch { "appeals" => tickets.Open("appeal", appealsFrom, self), "reports" => tickets.Open("report", reportsFrom, self), _ => 0 };

    // Where the header's Admin link goes: the overview, else the first page they may open
    public static string Home(Access a, string server) => a.CanManage ? $"/servers/{Uri.EscapeDataString(server)}#overview"
        : a.CanAdminister ? $"/servers/{Uri.EscapeDataString(server)}/admin" : "/moderate";
}
