using GmmPanel.Data;

namespace GmmPanel.Pages;

// What _StaffSide (and _StaffPick, on phones) draws: the servers to switch between, and the sections of the one picked. Lit: the item a page without
// sections of its own belongs to (Tasks, a ticket); elsewhere panel.js lights the open section.
public sealed record StaffSide(ServerChoices Servers, List<StaffMenu.Group> Groups, string? Lit)
{
    public bool IsLit(StaffMenu.Item item) => Lit != null && (item.Id == Lit || item.Also.Split(' ').Contains(Lit));

    // The sections that cover every server (Player history, appeals and reports, all servers ...): no server card above them on phones
    public string AllServers => string.Join(' ', Groups.Where(group => group.Everywhere).SelectMany(group => group.Items)
        .SelectMany(item => item.Also.Split(' ', StringSplitOptions.RemoveEmptyEntries).Prepend(item.Id)));

    public bool ForAll => Lit != null && AllServers.Split(' ').Contains(Lit);

    // The same sections in as few groups as a phone's menu needs: one per name, the lists for every server with the rest of
    // theirs. A link without a group is one by itself: the inbox, the server's overview, and all servers
    public List<StaffMenu.Group> Categories => Groups
        .GroupBy(group => group.Label.Length > 0 ? group.Label : group.Everywhere && !group.Inbox ? "All servers" : group.Items[0].Label)
        .Select(g => new StaffMenu.Group(g.Key, g.SelectMany(group => group.Items).ToList())).ToList();

    public static string Icon(StaffMenu.Group group) => group.Label switch
    {
        "Game" => "crosshair", "Moderation" => "gavel", "Players" => "players", _ => group.Items[0].Icon
    };
}
