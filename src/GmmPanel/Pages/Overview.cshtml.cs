using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// All servers at a glance, for staff: every server they're staff on as a card that opens it. Tasks and the audit log are tabs
// beside it, pages of their own.
public class OverviewModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly Tickets _tickets;
    private readonly AccessService _rights;

    public OverviewModel(PanelStore store, AgentRegistry registry, Tickets tickets, AccessService rights)
    {
        _store = store;
        _registry = registry;
        _tickets = tickets;
        _rights = rights;
    }

    public AllServers All { get; private set; } = new();

    // With one server, its own overview is all of them
    public async Task<IActionResult> OnGetAsync() => !await LoadAsync() ? Redirect("/denied")
        : All.Servers.Count == 1 ? LocalRedirect(All.Servers[0].Href) : Page();

    // The cards alone, and the numbers above every tab, each every 10 s: 204 while they're the same
    public async Task<IActionResult> OnGetLiveAsync() => await LoadAsync() ? new ChangedPartial(Partial("_Overview", All)) : Forbid();
    public async Task<IActionResult> OnGetCountsAsync() => await LoadAsync() ? new ChangedPartial(Partial("_AllServersCounts", All)) : Forbid();

    // The sidebar's server, and how many of theirs are up, on whatever staff page it stands beside (_StaffSide)
    public ServerView? Beside { get; private set; }

    public async Task<IActionResult> OnGetSideAsync(string? server)
    {
        if (!await LoadAsync())
            return Forbid();
        Beside = All.Servers.Select(theirs => theirs.View).FirstOrDefault(view => view.Name.Equals(server, StringComparison.OrdinalIgnoreCase));
        return Beside == null ? StatusCode(StatusCodes.Status204NoContent) : new ChangedPartial(Partial("_SideLive", this));
    }

    private async Task<bool> LoadAsync()
    {
        All = await AllServers.LoadAsync(Admin, _store, _registry, _tickets, _rights);
        return All.Servers.Count > 0 || Admin.IsPanelAdmin;
    }
}
