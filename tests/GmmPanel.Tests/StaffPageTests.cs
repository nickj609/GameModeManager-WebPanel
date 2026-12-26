using System.Net;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// The staff pages asked as a browser does: answering a report, what it says about the player, a list drawn again after an
// action, and Manage's 5-second refresh once the viewer's rights are gone
[Collection(AloneCollection.Name)]
public sealed class StaffPageTests(PanelApp app) : IClassFixture<PanelApp>
{
    private const string Rita = "76561198000000077", Leaver = "76561198000000078";

    private string Report(string text, string target = PanelApp.OnAlpha, string name = "Alice of Alpha")
    {
        var tickets = app.Get<Tickets>();
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "report", Server = "Alpha", SteamId = PanelApp.Player, Name = "Penny Player", TargetSteamId = target, TargetName = name, Text = text }));
        return tickets.List("report", "all", "").Single(t => t.Text == text).Id;
    }

    // The writer can't fill a report with replies and leave staff without a word, and staff's comment with the answer is kept
    // however many there are: it's what the writer waits for
    [Fact]
    public async Task StaffAlwaysHaveTheLastWord()
    {
        var tickets = app.Get<Tickets>();
        string id = Report("Aimbot, see 12:40.");
        Tickets.Comment By(string who, string text) => new("Name", who, DateTimeOffset.UtcNow, text, true);
        for (int i = 0; i < Tickets.MaxReplies; i++)
            Assert.True(tickets.AddComment(id, By(PanelApp.Player, $"reply {i}")));
        Assert.False(tickets.AddComment(id, By(PanelApp.Player, "one more")));
        while (tickets.AddComment(id, By(PanelApp.Owner, "staff")))
        {
        }
        Assert.Equal(Tickets.MaxComments, tickets.Find(id)!.Comments.Count);

        HttpResponseMessage answer = await app.As(PanelApp.ModAlpha).PostAsync($"/tickets/{id}?server=Alpha&handler=Answer", "pick=close&comment=Watched+it%2C+clean&show=true");
        Assert.Contains("Report closed.", await answer.Content.ReadAsStringAsync());
        Assert.Equal(("CLOSED", "Watched it, clean"), (tickets.Find(id)!.Status, tickets.Find(id)!.Comments[^1].Text));
        Assert.Contains("Someone already answered it.", await (await app.As(PanelApp.ModAlpha).PostAsync($"/tickets/{id}?server=Alpha&handler=Answer", "pick=close")).Content.ReadAsStringAsync());
    }

    // A report says where its player is now, and when they were last seen, only to staff of the servers it's about, as the
    // player's own page does
    [Fact]
    public async Task AReportTellsOnlyWhatTheReaderMayKnowOfThePlayer()
    {
        app.Get<History>().OnStatus("Beta", PanelApp.Playing((PanelApp.OnBeta, "Bob of Beta"), (Rita, "Rita Roams")));
        string id = Report("Wallhack on dust2.", Rita, "Rita Roams");

        string moderator = await app.As(PanelApp.ModAlpha).ReadAsync($"/tickets/{id}?server=Alpha");
        Assert.Contains("Rita Roams", moderator);
        Assert.DoesNotContain("/server/Beta", moderator);
        Assert.DoesNotContain("Last seen", moderator);
        Assert.Contains("/server/Beta", await app.As(PanelApp.Owner).ReadAsync($"/tickets/{id}?server=Alpha"));
    }

    // After a ban or a claim the list is drawn again where it was: the page and order it shows go along (Moderate.cshtml)
    [Fact]
    public async Task AListKeepsItsPageAndOrder()
    {
        string page = await app.As(PanelApp.ModAlpha).ReadAsync("/moderate?server=Alpha");
        Assert.Contains("hx-include=\"previous .mod-tools, find .list-at\"", page);
        string list = await app.As(PanelApp.ModAlpha).ReadAsync("/moderate?handler=List&server=Alpha&source=simpleadmin&list=bans&sort=-name");
        Assert.Matches(@"list-at"" hidden>\s*<input type=""hidden"" name=""page"" value=""1"">\s*<input type=""hidden"" name=""sort"" value=""-name"">", list);
    }

    // Who may open only one of Manage's two pages: the browser goes there, rather than the page being drawn inside the page
    [Fact]
    public async Task ARefreshNeverPutsAPageInsideThePage()
    {
        PanelApp.Person moderator = app.As(PanelApp.ModAlpha);
        HttpResponseMessage whole = await moderator.GetAsync("/servers/Alpha/admin");
        HttpResponseMessage part = await moderator.GetAsync("/servers/Alpha/admin?handler=Live", htmx: true);
        string to = whole.Headers.Location!.OriginalString;
        if (to == "/denied")
            Assert.Equal(HttpStatusCode.Forbidden, part.StatusCode);
        else
        {
            Assert.Equal("/servers/Alpha", to);
            Assert.Equal((HttpStatusCode.OK, to, ""), (part.StatusCode, part.Headers.GetValues("HX-Redirect").Single(), await part.Content.ReadAsStringAsync()));
        }
    }

    // The sidebar's line for the server comes with the page's refresh, so it can't say Online beside a page that says Offline
    [Fact]
    public async Task TheSidebarFollowsTheServer()
    {
        HttpResponseMessage body = await app.As(PanelApp.Owner).GetAsync("/servers/Alpha?handler=Live&rev=old", htmx: true);
        Assert.Contains("""<span class="side-now" hx-swap-oob="outerHTML:.side-now">""", await body.Content.ReadAsStringAsync());
    }

    // The player picked in Report has left the server since: still the one picked, not whoever is first in the list now
    [Fact]
    public async Task APickedPlayerWhoLeftStaysPicked()
    {
        app.Get<History>().OnStatus("Alpha", PanelApp.Playing((PanelApp.OnAlpha, "Alice of Alpha"), (Leaver, "Lee Left")));
        HttpResponseMessage page = await app.As(PanelApp.Player).PostAsync("/report", $"player={Leaver}%7CAlpha&reason=&text=x");
        Assert.Contains($"""<option value="{Leaver}|Alpha" selected>Lee Left</option>""", WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync()));
    }
}
