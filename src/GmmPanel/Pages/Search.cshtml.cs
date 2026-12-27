using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// The header's search (Ctrl+K): pages the viewer can open, servers by name, hostname, mode or map, and for staff the
// players the panel has seen. Answers with a short list of links for the dropdown. Pages and sections are named as the
// header, the staff sidebar (StaffMenu) and Site settings' rail name them, in the viewer's language, with where they are
// under the name ("Console", then "Arena")
[EnableRateLimiting("public")]
public class SearchModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly History _history;
    private readonly PublicData _data;
    private readonly Ranks _ranks;
    private readonly Tickets _tickets;
    private readonly Vips _vips;

    public SearchModel(PanelStore store, AgentRegistry registry, History history, PublicData data, Ranks ranks, Tickets tickets, Vips vips)
    {
        _store = store;
        _registry = registry;
        _history = history;
        _data = data;
        _ranks = ranks;
        _tickets = tickets;
        _vips = vips;
    }

    public sealed record Hit(string Href, string Label, string Detail, string Icon);

    public List<Hit> Hits { get; } = new();
    public string Query { get; private set; } = "";
    public bool FindsPlayers { get; private set; }   // Staff with the player history flag: the players the panel has seen

    // How many pages and sections show at most, before the servers and players
    private const int MaxPlaces = 6;

    public async Task<IActionResult> OnGetAsync(string? q)
    {
        Query = (q ?? "").Trim();
        if (Query.Length > 64)
            Query = Query[..64];
        PanelData data = _store.Current;
        string? server = Viewer == null ? null : Selection.Get(HttpContext, Viewer, _store);
        Access access = await AccessAsync(server);
        FindsPlayers = Viewer != null && access.Has(PanelPermissions.Need("history"));
        if (Query.Length == 0)
            return Partial("_SearchResults", this);
        bool Match(string? text) => text != null && text.Contains(Query, StringComparison.OrdinalIgnoreCase);
        bool staff = access.IsStaff;

        // Pages and sections, each with the words it's found by: its name, also in English (people often type that), the
        // line under it, and any others it stands for
        var places = new List<(Hit Hit, string[] Words)>();
        void Add(string href, string english, string label, string detail, string icon, params string[] words)
        {
            if (!places.Any(p => p.Hit.Href == href))
                places.Add((new(href, label, detail, icon), words.Prepend(english).Append(detail).ToArray()));
        }
        string page = T("Page");

        // The header's pages, by the header's rules (LayoutModel): Report is for players, as staff answer reports on Moderate
        bool stats = (data.Servers.Count > 0 && Features.On(data, "playtime")) || _ranks.Ready;
        foreach (SitePages.Entry entry in SitePages.Of(data).Where(p => SitePages.Listed(data, p) && p.Id switch
                 {
                     "stats" => stats, "bans" => _data.Offers("simpleadmin", "bans"), "report" => !staff && SitePages.On(data, p),
                     "skins" or "store" => Viewer != null && SitePages.On(data, p), _ => SitePages.On(data, p)
                 }))
            Add(SitePages.Href(data, entry.Id), entry.Label, SitePages.Label(data, entry.Id), page, entry.Icon);
        // Each game mode by its own name only: "mode" finds the page that has them all
        if (SitePages.Find("modes") is var modes && SitePages.On(data, modes))
            places.AddRange(GameModes.Labels(data.Servers.Where(s => Viewer == null || Viewer.CanUse(s.Name)).Select(s => _registry.Get(s.Name)))
                .Select(mode => (new Hit(ModesModel.PageOf(mode), mode, SitePages.Label(data, "modes"), modes.Icon), new[] { mode })));

        // The staff sections of the server they look after, as the sidebar has them; the overview's tabs (Console ...) each
        // on their own, and a pair of lists by the one asked for ("reports" opens Reports)
        if (staff && server != null && Viewer != null)
        {
            ServerView? view = _registry.Find(server);
            var others = await AccessForAll(data.Servers.Select(s => s.Name).Where(name => name != server && Viewer.CanUse(name)));
            bool several = others.Values.Any(other => other.IsStaff);
            string here = ServerNames.Label(server);
            foreach (StaffMenu.Group group in StaffMenu.Groups(Viewer, access, view, _tickets, _vips.Through(Viewer, server)?.Data, several))
            {
                string where = group.Everywhere ? T("All servers") : here;
                foreach (StaffMenu.Item item in group.Items)
                {
                    if (item.Id == "overview" && view != null)
                    {
                        foreach (StaffMenu.Item tab in StaffMenu.Tabs(access, view))
                            Add(tab.Href, tab.Label, T(tab.Label), where, tab.Icon);
                        continue;
                    }
                    // The dashboard's tabs: the tasks (the audit log is below, with the panel admins' own pages)
                    if (item.Also.Split(' ').Contains("tasks"))
                        Add("/tasks", "Tasks", T("Tasks"), where, "timer");
                    var parts = item.Parts ?? new();
                    string href = parts.Where(part => Match(T(part.Label)) || Match(part.Label)).ToList() is { Count: 1 } asked ? asked[0].Href : item.Href;
                    Add(href, item.Label, T(item.Label), where, item.Icon, parts.SelectMany(part => new[] { part.Label, T(part.Label) }).ToArray());
                }
            }
        }

        // Their own page, and for panel admins the audit log and Site settings with each of its sections (its rail's names)
        if (Viewer != null)
            Add("/profile", "My profile", T("My profile"), page, "teamplayer", "Discord", T("Appeals & reports"), T("Sign-ins"));
        if (Viewer?.IsPanelAdmin == true)
        {
            Add("/audit", "Audit log", T("Audit log"), page, "feather");
            Add("/site", "Site settings", T("Site settings"), page, "settings");
            string site = T("Site settings");
            foreach (SiteModel.Section section in SiteModel.Sections)
                Add($"/site#{section.Id}", section.Label, T(section.Label), site, section.Icon);
        }

        // Names that start with what's typed first, then names that have it, then the rest that match
        Hits.AddRange(places.Where(p => Match(p.Hit.Label) || p.Words.Any(Match))
            .OrderBy(p => p.Hit.Label.StartsWith(Query, StringComparison.OrdinalIgnoreCase) ? 0 : Match(p.Hit.Label) ? 1 : 2)
            .Select(p => p.Hit).Take(MaxPlaces));

        // Servers, by name, hostname, mode or map
        foreach (ServerEntry entry in data.Servers.Where(s => Viewer == null || Viewer.CanUse(s.Name)))
        {
            ServerView view = _registry.Get(entry.Name);
            var s = view.Status;
            string label = ServerNames.Label(entry.Name);
            if (Match(entry.Name) || Match(label) || Match(s?.Server?.Hostname) || Match(s?.Mode.Label) || Match(s?.Map.Label) || Match(s?.Map.Name))
                Hits.Add(new($"/server/{Uri.EscapeDataString(entry.Name)}", label,
                    s == null ? T("No status yet") : $"{s.Mode.Label} · {s.Map.Label} · {(view.Online ? s.Players : 0)}/{s.MaxPlayers}", "server"));
        }

        // Players the panel has seen
        if (FindsPlayers && Query.Length >= 2)
            foreach (var player in _history.Players(Query, 1, 6, await ServersWithAsync(PanelPermissions.Need("history"))).Rows)
                Hits.Add(new($"/players/{player.SteamId}", player.Name, $"{T("Player")} · {player.SteamId}", "teamplayer"));

        return Partial("_SearchResults", this);
    }
}
