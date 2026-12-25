using System.Net;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// What the panel promises about people (the Privacy page, the FAQ), read from its real pages: who sees a hidden profile's
// name, and what staff read about someone who never played on their servers
[Collection(AloneCollection.Name)]
public sealed class PrivacyTests(PanelApp app) : IClassFixture<PanelApp>
{
    private const string Penny = PanelApp.Player, Name = "Penny Player";   // Played on Alpha

    [Fact]
    public async Task AHiddenProfileSaysOnlyThatItsPrivate()
    {
        string address = $"/u/{Penny}";
        Assert.Contains(Name, await app.Visitor.ReadAsync(address));
        app.Get<UserPrefs>().SetHidden(Penny, true);
        // Everything the page sends counts: the title, the link preview, the picture's letter, the search box and the breadcrumbs
        foreach (string? person in new[] { null, PanelApp.ModBeta })
        {
            string page = await app.As(person).ReadAsync(address);
            Assert.Contains("<h1 class=\"\">Private profile</h1>", page.Replace("<h1>", "<h1 class=\"\">"));
            Assert.Contains("<title>Private profile", page);
            Assert.Contains(">?</span>", page);
            Assert.DoesNotContain("Penny", page);
        }
        // Staff who read player history on a server they played on, and themselves
        foreach (string person in new[] { PanelApp.ModAlpha, PanelApp.AdminAlpha, PanelApp.Owner })
        {
            string page = await app.As(person).ReadAsync(address);
            Assert.Contains($">{Name}</h1>", page);
            Assert.Contains("hidden-tag", page);
            Assert.Contains("<title>Private profile", page);
        }
        Assert.Contains($">{Name}</h1>", await app.As(Penny).ReadAsync(address));
    }

    // A player's page for staff: what the panel kept about them is for staff of a server they've been on
    [Fact]
    public async Task StaffReadOnlyAboutPlayersOfTheirServers()
    {
        app.Get<UserPrefs>().SetDiscord(PanelApp.OnBeta, "bob.example");
        string address = $"/players/{PanelApp.OnBeta}";
        foreach (string person in new[] { PanelApp.ModAlpha, PanelApp.AdminAlpha })
        {
            string page = await app.As(person).ReadAsync(address + "?server=Alpha");
            foreach (string kept in new[] { "Bob of Beta", "/server/Beta", "bob.example", "First seen", "Last seen" })
                Assert.DoesNotContain(kept, page);
            Assert.Contains("Not seen on your servers yet.", page);
            Assert.Contains("bans of Alpha", page);   // CS2-SimpleAdmin's record of them, from the viewer's server
        }
        foreach (string person in new[] { PanelApp.ModBeta, PanelApp.Owner })
        {
            string page = await app.As(person).ReadAsync(address + "?server=Beta");
            foreach (string kept in new[] { "Bob of Beta", "/server/Beta", "bob.example", "First seen" })
                Assert.Contains(kept, page);
        }
        // Seen on the viewer's server before, on another one now: who they are, not where they are
        app.Get<History>().OnStatus("Beta", PanelApp.Playing((PanelApp.OnBeta, "Bob of Beta"), (PanelApp.Removed, "Rita Roams")));
        app.Get<History>().OnStatus("Alpha", PanelApp.Playing((PanelApp.Removed, "Rita Roams")));
        app.Get<History>().OnStatus("Alpha", PanelApp.Playing());
        string rita = await app.As(PanelApp.ModAlpha).ReadAsync($"/players/{PanelApp.Removed}?server=Alpha");
        Assert.Contains("Rita Roams", rita);
        Assert.DoesNotContain("/server/Beta", rita);
        Assert.Contains("/server/Beta", await app.As(PanelApp.ModBeta).ReadAsync($"/players/{PanelApp.Removed}?server=Beta"));
    }

    // The Privacy page names what the panel stores in the browser: a cookie that isn't one of these belongs in its text (and
    // in its translations) first
    [Fact]
    public async Task ThePrivacyPageNamesEveryCookie()
    {
        var cookies = new SortedSet<string>(StringComparer.Ordinal);
        async Task Collect(Task<HttpResponseMessage> request)
        {
            if ((await request).Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? set))
                cookies.UnionWith(set.Select(c => c.Split('=')[0]));
        }
        PanelApp.Person someone = await app.SignInAsync(PanelApp.ModAlpha);
        await Collect(someone.PostAsync("/signin?handler=Dev", $"steamId={PanelApp.ModAlpha}"));
        foreach (string page in new[] { "/", "/privacy", "/stats", "/profile", "/servers/Alpha", "/moderate?server=Alpha", "/tasks" })
            await Collect(someone.GetAsync(page));
        await Collect(app.Stranger().GetAsync("/"));
        await Collect(someone.PostAsync("/lang", "code=de&back=/"));
        await Collect(someone.PostAsync("/profile?handler=StaffList", "listed=false"));
        Assert.Equal(new[] { ".AspNetCore.Mvc.CookieTempDataProvider", "gmm.lang", "gmm.server", "gmmpanel", "gmmpanel.af" }, cookies);
        Assert.Contains("Its cookies are your sign-in, the picked server, the language, one that protects forms and, for a moment, one that carries a message to the next page.",
            await app.Visitor.ReadAsync("/privacy"));
    }

    [Fact]
    public async Task AHiddenProfilesLoadoutsArentThere()
    {
        const string Someone = PanelApp.ModBeta;
        var loadouts = app.Get<Loadouts>();
        Assert.True(loadouts.Add(Someone, "Reds", new() { new(7, "t", 44, "0.1", "1", "", false, "AK-47 | Example", "", "") }));
        string address = $"/u/{Someone}/loadout/{loadouts.Of(Someone)[0].Id}";
        Assert.Equal(HttpStatusCode.OK, (await app.Visitor.GetAsync(address)).StatusCode);
        app.Get<UserPrefs>().SetHidden(Someone, true);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Visitor.GetAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.As(Someone).GetAsync(address)).StatusCode);
    }
}
