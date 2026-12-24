using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// A report's evidence link (Tickets.EvidenceLink): it's shown to staff as a link and sent to Discord as a button, so only a
// plain web address is taken
public sealed class EvidenceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public EvidenceTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => TestFolder.Delete(_folder);

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abc123", "https://www.youtube.com/watch?v=abc123")]
    [InlineData("  http://example.gg/clip.mp4  ", "http://example.gg/clip.mp4")]
    [InlineData("HTTPS://Example.gg/Demo", "https://example.gg/Demo")]
    [InlineData("https://example.gg/<script>", "https://example.gg/%3Cscript%3E")]    // Escaped, as .NET writes it
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void TakesWebAddresses(string? typed, string kept) => Assert.Equal(kept, Tickets.EvidenceLink(typed));

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<b>hi</b>")]
    [InlineData("ftp://example.gg/demo.dem")]
    [InlineData("file:///etc/passwd")]
    [InlineData("steam://connect/1.2.3.4")]
    [InlineData("example.gg/clip")]                        // Not a whole address
    [InlineData("/clips/1")]
    [InlineData("https://user:pass@example.gg/clip")]      // A name before @ makes a link read as another site's
    [InlineData("https://youtube.com@example.gg/clip")]
    [InlineData("https://example.gg/a clip")]              // Spaces
    [InlineData("https://example.gg/\tclip")]
    [InlineData("https://")]
    public void RefusesAnythingElse(string typed) => Assert.Null(Tickets.EvidenceLink(typed));

    [Fact]
    public void RefusesLongLinks()
    {
        string link = "https://example.gg/" + new string('a', Tickets.MaxEvidence - "https://example.gg/".Length);
        Assert.Equal(link, Tickets.EvidenceLink(link));
        Assert.Null(Tickets.EvidenceLink(link + "a"));
        Assert.Null(Tickets.EvidenceLink("https://example.gg/" + new string('é', 200)));   // Short as typed, too long escaped
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abc123", "youtube.com")]
    [InlineData("https://medal.tv/clips/1", "medal.tv")]
    [InlineData("not a link", "")]
    public void ShowsWhereALinkGoes(string link, string host) => Assert.Equal(host, Tickets.EvidenceHost(link));

    // The column comes in a new schema step: a panel.db from before it keeps its reports, which have no link
    [Fact]
    public void OlderReportsKeepTheirRowsAndGetNoLink()
    {
        var store = new PanelStore(_folder);
        var tickets = new Tickets(store, NullLogger<Tickets>.Instance);
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "report", Server = "Production", SteamId = "1", TargetSteamId = "2", Text = "Wallhacks all game long." }));
        // Back to the first version, as a panel.db from before the step is
        store.Db.Write((c, t) =>
        {
            PanelDb.Execute(c, t, "ALTER TABLE tickets DROP COLUMN evidence");
            PanelDb.Execute(c, t, "UPDATE schema SET version = 1 WHERE store = 'tickets'");
        });

        var upgraded = new Tickets(store, NullLogger<Tickets>.Instance);
        Tickets.Ticket kept = Assert.Single(upgraded.By("1"));
        Assert.Equal("Wallhacks all game long.", kept.Text);
        Assert.Equal("", kept.Evidence);

        Assert.Null(upgraded.Add(new Tickets.Ticket { Kind = "report", Server = "Production", SteamId = "3", TargetSteamId = "2", Text = "Aimbot on every round.", Evidence = "https://example.gg/clip" }));
        Assert.Equal("https://example.gg/clip", Assert.Single(new Tickets(store, NullLogger<Tickets>.Instance).By("3")).Evidence);
    }
}
