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
        var all = Assert.Single(groups.Single(g => g.Everywhere && g.Label.Length == 0).Items);
        Assert.Equal(("all", "Dashboard"), (all.Id, all.Label));
        Assert.DoesNotContain(groups.SelectMany(g => g.Items), item => item.Id == "tasks");   // A tab of the dashboard
    }

    [Fact]
    public void TasksShowOnlyForThoseWhoMayRunThem()
    {
        string Also(bool runsTasks) => Groups(runsTasks).SelectMany(g => g.Items).Single(item => item.Id == "all").Also;
        Assert.Equal("tasks", Also(runsTasks: true));
        Assert.Equal("", Also(runsTasks: false));
    }

    // The one link with a count of what's waiting ends Players, which covers every server
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AppealsAndReportsEndPlayers(bool several)
    {
        var groups = AdminGroups("76561198000000001", several);

        var players = groups.Single(g => g.Label == "Players");
        Assert.True(players.Everywhere);
        Assert.Equal("Appeals & reports", players.Items[^1].Label);
        Assert.Equal(new[] { "appeals", "reports" }, players.Items[^1].Parts!.Select(part => part.Id));
        Assert.DoesNotContain(groups.Where(g => g != players).SelectMany(g => g.Items), item => item.Id is "appeals" or "reports");
        Assert.Equal("overview", Assert.Single(groups[0].Items).Id);   // The sidebar's first link
    }

    // A tab of the dashboard with several servers, of the server's overview with one: no link of its own, but the link of the page
    // it's on is lit for it. Panel admins only
    [Theory]
    [InlineData(true, "all")]
    [InlineData(false, "overview")]
    public void TheAuditLogIsATabForPanelAdmins(bool several, string on)
    {
        var items = AdminGroups(Owner, several).SelectMany(g => g.Items).ToList();
        Assert.DoesNotContain(items, item => item.Id == "audit");
        Assert.Equal(on, Assert.Single(items, item => item.Also.Split(' ').Contains("audit")).Id);

        Assert.DoesNotContain(AdminGroups("76561198000000001", several).SelectMany(g => g.Items), item => item.Also.Split(' ').Contains("audit"));
    }

    private const string Owner = "76561198000000000";   // The only panel admin

    private List<StaffMenu.Group> AdminGroups(string steamId, bool several)
    {
        var store = new PanelStore(_dir);
        store.Change(data => { if (data.Admins.Count == 0) data.Admins.Add(new AdminEntry { SteamId = Owner, Name = "Owner" }); });
        var root = new Access(true, false, new HashSet<string> { Flags.Root }, new List<string>());
        return StaffMenu.Groups(PanelUser.ForTask(steamId, "Staff", store), root, new ServerView("Production"), new Tickets(store, NullLogger<Tickets>.Instance), null, several);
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
