using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Pages;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The Admin sidebar with several servers: Appeals & reports on top, one Overview (the server's), and the dashboard, tasks and
// audit log as links of their own
public sealed class StaffMenuTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public StaffMenuTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TestFolder.Delete(_dir);

    private List<StaffMenu.Group> Groups(bool runsTasks)
    {
        var store = new PanelStore(_dir);
        var tickets = new Tickets(store, NullLogger<Tickets>.Instance);
        PanelUser me = PanelUser.ForTask("76561198000000001", "Moderator", store);   // Not a panel admin: no audit log
        var root = new Access(true, false, new HashSet<string> { Flags.Root }, new List<string>());
        return StaffMenu.Groups(me, root, new ServerView("Production"), tickets, null, several: true, runsTasks: runsTasks);
    }

    [Fact]
    public void AllServersHasItsOwnLinksAndNoSecondOverview()
    {
        var groups = Groups(runsTasks: true);

        Assert.Single(groups.SelectMany(g => g.Items), item => item.Label == "Overview");
        var all = groups.Single(g => g.Everywhere && g.Label.Length == 0 && !g.Inbox);
        Assert.Equal(new[] { ("all", "Dashboard"), ("tasks", "Tasks") }, all.Items.Select(item => (item.Id, item.Label)));
        Assert.All(all.Items, item => Assert.Equal("", item.Also));   // No tabs on their pages any more
    }

    [Fact]
    public void TasksShowOnlyForThoseWhoMayRunThem() =>
        Assert.Equal(new[] { "all" }, Groups(runsTasks: false).Single(g => g.Everywhere && g.Label.Length == 0 && !g.Inbox).Items.Select(item => item.Id));

    // The one link with a count of what's waiting leads the sidebar, on its own, for every server; the players' lists follow the server's
    [Fact]
    public void AppealsAndReportsLeadTheSidebar()
    {
        var groups = Groups(runsTasks: true);

        var inbox = groups[0];
        Assert.True(inbox.Inbox);
        Assert.True(inbox.Everywhere);
        var link = Assert.Single(inbox.Items);
        Assert.Equal("Appeals & reports", link.Label);
        Assert.Equal(new[] { "appeals", "reports" }, link.Parts!.Select(part => part.Id));
        Assert.DoesNotContain(groups.Skip(1).SelectMany(g => g.Items), item => item.Id is "appeals" or "reports");
        Assert.True(groups.Single(g => g.Label == "Players").Everywhere);
    }

    // With one server there is no all-servers group: a panel admin's audit log is the sidebar's last link, after the server's
    // sections (the server's overview leads that sidebar, then appeals and reports)
    [Fact]
    public void WithOneServerTheAuditLogComesLast()
    {
        var store = new PanelStore(_dir);
        store.Change(data => data.Admins.Add(new AdminEntry { SteamId = "76561198000000000", Name = "Owner" }));
        var tickets = new Tickets(store, NullLogger<Tickets>.Instance);
        PanelUser me = PanelUser.ForTask("76561198000000000", "Owner", store);
        var root = new Access(true, false, new HashSet<string> { Flags.Root }, new List<string>());

        var groups = StaffMenu.Groups(me, root, new ServerView("Production"), tickets, null, several: false);

        Assert.Equal("audit", Assert.Single(groups[^1].Items).Id);
        Assert.Single(groups.SelectMany(g => g.Items), item => item.Id == "audit");
    }

    // Open reports counted like appeals: only those from servers where the viewer answers reports
    [Fact]
    public void OpenReportsAreTheViewersServersOnly()
    {
        var store = new PanelStore(_dir);
        var tickets = new Tickets(store, NullLogger<Tickets>.Instance);
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "report", Server = "Production", SteamId = "76561198000000010", TargetSteamId = "76561198000000011", Text = "Aimbot on Production" }));
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "report", Server = "Staging", SteamId = "76561198000000012", TargetSteamId = "76561198000000013", Text = "Aimbot on Staging" }));
        PanelUser me = PanelUser.ForTask("76561198000000001", "Moderator", store);
        var root = new Access(true, false, new HashSet<string> { Flags.Root }, new List<string>());

        int Reports(Func<string, bool>? from) => StaffMenu.Groups(me, root, new ServerView("Production"), tickets, null, several: true, reportsFrom: from)
            .SelectMany(g => g.Items).SelectMany(item => item.Parts ?? new List<StaffMenu.Item> { item }).Single(item => item.Id == "reports").Open;

        Assert.Equal(1, Reports(server => server == "Production"));
        Assert.Equal(2, Reports(null));   // Panel admins: every server
    }
}
