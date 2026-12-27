using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;

namespace GmmPanel.Pages;

// What the pages that cover every server share (_AllServersTabs): the servers someone is staff on, offline ones first, then the
// busiest, with how many are up, who's playing, what's waiting, and which of the tabs they may open.
public sealed class AllServers
{
    public List<(ServerView View, string Href)> Servers { get; private set; } = new();
    public int Up => Servers.Count(server => server.View.Online);
    public int Playing => Servers.Sum(server => Players(server.View));
    // Null for someone who may not open them on any server (the sidebar's rules)
    public int? Reports { get; private set; }
    public int? Appeals { get; private set; }
    public bool RunsTasks { get; private set; }
    public bool ReadsAudit { get; private set; }

    private static int Players(ServerView view) => view.Online ? view.Status?.Players ?? 0 : 0;

    public static async Task<AllServers> LoadAsync(PanelUser user, PanelStore store, AgentRegistry registry, Tickets tickets, AccessService rights)
    {
        var all = new AllServers { ReadsAudit = user.IsPanelAdmin };
        var lists = new HashSet<string>();
        var servers = store.Current.Servers.Where(server => user.CanUse(server.Name)).ToList();
        // Asked at once, and a slow server's last answer shown meanwhile, as on the other pages (PanelPage.AccessFor)
        var known = await rights.ForAllAsync(user, servers.Select(server => server.Name), quick: true);
        foreach (ServerEntry server in servers)
        {
            Access access = known[server.Name];
            if (!access.IsStaff)
                continue;
            ServerView view = registry.Get(server.Name);
            all.RunsTasks |= TaskKinds.AnyAllowed(access, view.Status);
            // Their way in, as the header's Admin link: Moderate has to be told which server
            string home = StaffMenu.Home(access, server.Name);
            all.Servers.Add((view, home == "/moderate" ? $"/moderate?server={Uri.EscapeDataString(server.Name)}" : home));
            lists.UnionWith(ModerateModel.ShownTo(access, ModerateModel.SourcesOf(view, vips: null)).Select(tab => tab.Id));
        }
        all.Servers = all.Servers.OrderBy(server => server.View.Online).ThenByDescending(server => Players(server.View))
            .ThenBy(server => ServerNames.Label(server.View.Name), StringComparer.OrdinalIgnoreCase).ToList();
        // Reports and appeals: those for servers where they answer them (Tickets.Visible)
        all.Reports = lists.Contains("reports") ? tickets.Open("report", From(user, known, PanelPermissions.Need("reports")), user.Self) : null;
        all.Appeals = lists.Contains("appeals") ? tickets.Open("appeal", From(user, known, PanelPermissions.Need("appeals")), user.Self) : null;
        return all;
    }

    // The servers where they have that flag (null: every server, panel admins)
    private static Func<string, bool>? From(PanelUser user, Dictionary<string, Access> known, string flag) =>
        user.IsPanelAdmin ? null : server => known.GetValueOrDefault(server)?.Has(flag) == true;
}
