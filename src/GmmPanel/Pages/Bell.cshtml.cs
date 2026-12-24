using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// The header's bell, for everyone signed in, every minute: their own unread notices (Notices.cs checks for new ones), and
// for staff the open appeals and reports they can answer. It never asks a server for anyone's rights: it reads what the
// pages already found (AccessService.Known), so an open tab costs the game servers nothing
public class BellModel : PanelPage
{
    private readonly Tickets _tickets;
    private readonly PanelStore _store;
    private readonly Notices _notices;
    private readonly AccessService _rights;

    public BellModel(Tickets tickets, PanelStore store, Notices notices, AccessService rights)
    {
        _tickets = tickets;
        _store = store;
        _notices = notices;
        _rights = rights;
    }

    public int Unread { get; private set; }
    public List<Notices.Notice> Items { get; private set; } = new();
    public int Appeals { get; private set; } = -1;
    public int Reports { get; private set; } = -1;

    public async Task<IActionResult> OnGetAsync()
    {
        if (Viewer == null)
            return new EmptyResult();
        Dictionary<string, Access?> known = Known(Viewer, _store, _rights);
        await _notices.CheckQuickAsync(Viewer, Highest(known));
        Unread = _notices.Unread(Viewer.SteamId);
        Items = _notices.For(Viewer.SteamId).Take(12).ToList();
        Access access = _rights.Cached(Viewer, Selection.Get(HttpContext, Viewer, _store));
        if (FeatureOn("appeals") && access.Has(PanelPermissions.Need("appeals")))
            Appeals = _tickets.Open("appeal", From(Viewer, known, PanelPermissions.Need("appeals")));   // Only those they may answer
        if (FeatureOn("reports") && access.Has(PanelPermissions.Need("reports")))
            Reports = _tickets.Open("report", From(Viewer, known, PanelPermissions.Need("reports")));   // Only their servers' (Tickets.Visible)
        return Page();
    }

    // Opening the menu marks them read
    public IActionResult OnPostRead()
    {
        if (Viewer != null)
            _notices.MarkRead(Viewer.SteamId);
        return new NoContentResult();
    }

    // "Clear all": empties their own list (staff's open reports and appeals stay: they go when handled)
    public IActionResult OnPostClear()
    {
        if (Viewer != null)
            _notices.Clear(Viewer.SteamId);
        return new NoContentResult();
    }

    // What's known of their rights on each of their servers, without asking (null: nothing in 12 hours)
    public static Dictionary<string, Access?> Known(PanelUser user, PanelStore store, AccessService rights) =>
        store.Current.Servers.Select(s => s.Name).Where(user.CanUse).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(name => name, name => rights.Known(user, name), StringComparer.OrdinalIgnoreCase);

    // Their highest role from that, or null while a server's is unknown: a role they hold there could be the highest, so
    // "You're no longer Moderator" mustn't follow from not knowing
    public static Access? Highest(Dictionary<string, Access?> known)
    {
        Access best = Access.Visitor;
        foreach (Access? a in known.Values)
        {
            if (a == null)
                return null;
            if (a.Rank > best.Rank)
                best = a;
        }
        return best;
    }

    // The servers whose tickets they may read for that flag, from what's known (null: every server, panel admins)
    public static Func<string, bool>? From(PanelUser user, Dictionary<string, Access?> known, string flag) =>
        user.IsPanelAdmin ? null : server => known.GetValueOrDefault(server)?.Has(flag) == true;

    // Their highest role on any server (Admin, then a moderator group, then VIP, then Player), asked now (the VIP page)
    public static async Task<Access> HighestAsync(PanelPage page, PanelStore store)
    {
        Access best = Access.Visitor;
        var names = store.Current.Servers.Select(s => s.Name).Where(page.Viewer!.CanUse).ToList();
        var rights = await page.AccessForAll(names);   // At once: a slow server holds up none of the others
        foreach (string name in names)
        {
            Access a = rights[name];
            if (a.Rank > best.Rank)
                best = a;
        }
        return best;
    }
}
