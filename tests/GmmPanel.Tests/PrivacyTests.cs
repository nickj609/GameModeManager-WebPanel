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

    // What a public profile shows is on the Privacy page while it's shown, and staff's notes always are
    [Fact]
    public async Task ThePrivacyPageSaysWhatsKeptAndWhatAProfileShows()
    {
        const string Rank = "Your rank, stats, completed missions and achievements.", Fame = "Your places in the hall of fame.", Loadouts = "The loadouts you've saved.",
            Basics = "how long you've played, on which days, maps and servers, and where you're playing or when you were last seen.", Hide = "On your profile you can hide all of it, or only parts.";
        var before = new Dictionary<string, bool>(app.Get<PanelStore>().Current.Integrations);
        async Task<string> WithAsync(bool profiles, bool rest)
        {
            app.Get<PanelStore>().Change(data =>
            {
                data.Integrations["feature:profiles"] = profiles;
                foreach (string feature in new[] { "ranks", "seasons", "skins" })
                    data.Integrations["feature:" + feature] = rest;
            });
            return await app.Visitor.ReadAsync("/privacy");
        }
        try
        {
            string page = await WithAsync(profiles: true, rest: true);
            Assert.All(new[] { Basics, Rank, Fame, Loadouts, Hide }, part => Assert.Contains(part, page));
            page = await WithAsync(profiles: true, rest: false);
            Assert.All(new[] { Basics, Hide }, part => Assert.Contains(part, page));
            Assert.All(new[] { Rank, Fame, Loadouts }, part => Assert.DoesNotContain(part, page));
            page = await WithAsync(profiles: false, rest: true);
            Assert.All(new[] { Basics, Rank, Fame, Loadouts, Hide }, part => Assert.DoesNotContain(part, page));

            Assert.Contains("They're kept until whoever wrote them, or a panel admin, deletes them.", page);
            Assert.Contains("the panel's owner can delete your player history, your chat and the staff notes about you", page);
            // The audit log's lines about players, and the copies of them
            Assert.Contains("take your name, SteamID and IP address out of the audit log", page);
            Assert.Contains("It also names the players these actions are about, and whoever sends a report, an appeal or a reply.", page);
            Assert.Contains($"The panel's log files repeat it, and are kept {app.Get<PanelStore>().Current.Retention.LogDays} days.", page);
            Assert.Contains("Log files and backups can hold copies for longer.", page);
        }
        finally
        {
            app.Get<PanelStore>().Change(data => data.Integrations = before);
        }
    }

    // Bans in the owner's Discord are said only while they go there: a webhook, with what staff do ticked
    [Fact]
    public async Task ThePrivacyPageSaysWhenBansGoToDiscord()
    {
        const string Said = "Bans, mutes and kicks given from the panel also go to staff's Discord";
        var discord = app.Get<Discord>();
        Discord.DiscordSettings before = discord.Settings;
        try
        {
            foreach (var (url, actions, said) in new[] { ("", true, false), ("https://discord.com/api/webhooks/1/example", false, false), ("https://discord.com/api/webhooks/1/example", true, true) })
            {
                discord.Save(new Discord.DiscordSettings { Url = url, Servers = false, Tickets = false, Actions = actions });
                string page = await app.Visitor.ReadAsync("/privacy");
                Assert.Equal(said, page.Contains(Said));
                Assert.DoesNotContain("api/webhooks", page);
            }
        }
        finally
        {
            discord.Save(before);
        }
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
