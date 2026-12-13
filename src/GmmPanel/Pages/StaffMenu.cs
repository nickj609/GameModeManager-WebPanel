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
    public sealed record Item(string Id, string Label, string Icon, string Href, int Open = 0);
    public sealed record Group(string Label, List<Item> Items);

    private static readonly (string Id, string Label, string Icon)[] Game =
    {
        ("maps", "Maps", "random"), ("modes", "Modes", "trophy"), ("settings", "Settings", "check"), ("rounds", "Rounds", "replay"),
        ("actions", "Actions", "fast"), ("warmup", "Warmup", "timer"), ("rotation", "Rotation", "refresh"), ("matchzy", "MatchZy", "star"),
        ("events", "Recent events", "list")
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

    // The groups with something in them. A server that never reported has no Game or Server sections to open
    public static List<Group> Groups(PanelUser me, Access a, ServerView? view, Tickets tickets)
    {
        var groups = new List<Group>();
        StatusSnapshot? s = view?.Status;
        if (view != null && s != null)
        {
            string manage = $"/servers/{Uri.EscapeDataString(view.Name)}";
            List<Item> Sections((string Id, string Label, string Icon)[] all, string page) => all
                .Where(x => Allowed(x.Id, a, s) && (x.Id != "matchzy" || s.MatchZy != null))
                .Select(x => new Item(x.Id, x.Label, x.Icon, $"{page}#{x.Id}")).ToList();
            if (a.CanManage)
                groups.Add(new("Game", Sections(Game, manage)));
            if (a.CanAdminister)
                groups.Add(new("Server", Sections(Server, manage + "/admin")));
        }
        if (view != null && a.IsStaff)
            groups.AddRange(ModerateModel.ShownTo(a, ModerateModel.SourcesOf(view)).GroupBy(tab => tab.Group)
                .Select(g => new Group(g.Key, g.Select(tab => new Item(tab.Id, tab.Label, tab.Icon, $"/moderate#{tab.Id}", OpenCount(tickets, tab.Id))).ToList())));
        var tools = new List<Item>();
        if (a.IsStaff && (a.CanManage || a.CanAdminister))
            tools.Add(new("tasks", "Tasks", "clock", "/tasks"));
        if (me.IsPanelAdmin)
            tools.Add(new("audit", "Audit log", "shield", "/audit"));
        groups.Add(new("Tools", tools));
        return groups.Where(g => g.Items.Count > 0).ToList();
    }

    // Open appeals and reports, beside their names
    private static int OpenCount(Tickets tickets, string tab) => tab switch { "appeals" => tickets.Open("appeal"), "reports" => tickets.Open("report"), _ => 0 };

    // Where the header's Staff link goes: the first page they may open
    public static string Home(Access a, string server) => a.CanManage ? $"/servers/{Uri.EscapeDataString(server)}"
        : a.CanAdminister ? $"/servers/{Uri.EscapeDataString(server)}/admin" : "/moderate";
}
