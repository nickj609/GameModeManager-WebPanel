using System.Text.Json;
using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// Appeals go to the staff of the servers that issued the ban, reports to the server they came from, and staff notes stay
// with the server they were written on; what came before 2.7.0 (no server) stays visible to all staff, as it was
public sealed class TicketScopeTests
{
    private static readonly Func<string, bool> OnlyProduction = server => server == "Production";

    private static Tickets.Ticket Appeal(params string[] servers) => new() { Kind = "appeal", Servers = servers.ToList() };

    [Fact]
    public void AppealGoesToTheServersThatIssuedTheBan()
    {
        Assert.True(Tickets.Visible(Appeal("Production"), OnlyProduction));
        Assert.True(Tickets.Visible(Appeal("Surf", "Production"), OnlyProduction));
        Assert.False(Tickets.Visible(Appeal("Surf"), OnlyProduction));
    }

    [Fact]
    public void AppealNamingNoServerIsForAllStaff()
    {
        Assert.True(Tickets.Visible(Appeal(), OnlyProduction));
        Assert.True(Tickets.Visible(Appeal("Surf"), null));   // Panel admins: every server
    }

    [Fact]
    public void ReportGoesToItsServer()
    {
        Assert.True(Tickets.Visible(new Tickets.Ticket { Kind = "report", Server = "Production" }, OnlyProduction));
        Assert.False(Tickets.Visible(new Tickets.Ticket { Kind = "report", Server = "Surf" }, OnlyProduction));
    }

    [Fact]
    public void IssuersAreTheServersWhoseAddressMatchesAnActiveBan()
    {
        var bans = new List<Dictionary<string, string?>>
        {
            new() { ["status"] = "ACTIVE", ["origin"] = "203.0.113.10:27015" },
            new() { ["status"] = "EXPIRED", ["origin"] = "203.0.113.10:27020" },   // Over: not what the appeal is about
            new() { ["status"] = "ACTIVE", ["origin"] = null },                    // From a server SimpleAdmin doesn't name
            new() { ["status"] = "ACTIVE" },                                       // GameModeManager before 2.7.0
        };
        var servers = new List<(string, string?)> { ("Production", "203.0.113.10:27015"), ("Surf", "203.0.113.10:27020"), ("Retakes", null) };
        Assert.Equal(new[] { "Production" }, Tickets.Issuers(bans, servers));
        Assert.Empty(Tickets.Issuers(bans.Skip(1), servers));
    }

    [Fact]
    public void OpenCountsOnlyWhatTheViewerMayAnswer()
    {
        string dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var tickets = new Tickets(new PanelStore(dir), NullLogger<Tickets>.Instance);
            Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "appeal", SteamId = "1", TargetSteamId = "1", Text = "Please lift it, I was wrong.", Servers = new() { "Surf" } }));
            Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "appeal", SteamId = "2", TargetSteamId = "2", Text = "Please lift it, I was wrong." }));
            Assert.Equal(1, tickets.Open("appeal", OnlyProduction));
            Assert.Equal(2, tickets.Open("appeal"));
            // The servers are kept, and copies don't share the list
            Tickets.Ticket found = tickets.List("appeal", "open", "").Single(t => t.SteamId == "1");
            found.Servers.Add("Production");
            Assert.Equal(new[] { "Surf" }, tickets.List("appeal", "open", "").Single(t => t.SteamId == "1").Servers);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NotesFromBefore270ReadWithNoServer()
    {
        var note = JsonSerializer.Deserialize<PlayerNotes.Note>("""{"id":"a1","at":"2026-12-01T00:00:00Z","bySteamId":"1","byName":"Mod","text":"warned"}""", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("", note.Server);
    }
}
