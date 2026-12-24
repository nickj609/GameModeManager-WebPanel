using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Pages;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The Admin sidebar with several servers: one Overview (the server's), All servers' list, tasks and audit log as links of
// their own, and Appeals & reports first among the players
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
        var all = groups.Single(g => g.Everywhere && g.Label.Length == 0);
        Assert.Equal(new[] { ("all", "Servers"), ("tasks", "Tasks") }, all.Items.Select(item => (item.Id, item.Label)));
        Assert.All(all.Items, item => Assert.Equal("", item.Also));   // No tabs on their pages any more
    }

    [Fact]
    public void TasksShowOnlyForThoseWhoMayRunThem() =>
        Assert.Equal(new[] { "all" }, Groups(runsTasks: false).Single(g => g.Everywhere && g.Label.Length == 0).Items.Select(item => item.Id));

    [Fact]
    public void AppealsAndReportsLeadThePlayers()
    {
        var players = Groups(runsTasks: true).Single(g => g.Label == "Players");

        Assert.Equal("Appeals & reports", players.Items[0].Label);
        Assert.True(players.Everywhere);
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
