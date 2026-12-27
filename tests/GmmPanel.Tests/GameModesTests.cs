using System.Net;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// Game modes, on the Servers page and their own: who's playing them, what a mode nobody described shows, its look without a
// picture, the search and a shared link to one
[Collection(AloneCollection.Name)]
public sealed class GameModesTests(PanelApp app) : IClassFixture<PanelApp>, IAsyncLifetime
{
    // Alpha is on Surf, which it sets up its own way. Nothing says what Potato is
    private static string Status(int players) => $$"""
        {"players":{{players}},"maxPlayers":10,"map":{"name":"surf_example"},"roster":[],"mode":{"name":"Surf","displayName":"Surf"},
         "maps":[{"name":"potato_farm","displayName":"Potato Farm"}],
         "modes":[{"name":"Casual","maps":["de_dust2"]},{"name":"Potato","displayName":"Hot Potato","maps":["potato_farm","aim_example"]},
                  {"name":"Surf","maps":["surf_example"],"rules":{"mp_timelimit":"30","mp_maxrounds":"0"} } ]}
        """;

    private PanelStore Store => app.Get<PanelStore>();
    private Task<string> ReadAsync(string page) => app.Visitor.ReadAsync(page);
    private static string Body(string page) => Regex.Match(page, "<main.*</main>", RegexOptions.Singleline).Value;

    public Task InitializeAsync()
    {
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Status(3));
        Store.Change(data => data.Site.HomeModes = true);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        Store.Change(data => data.Site.HomeModes = false);
        return Task.CompletedTask;
    }

    // A server that's on a mode with nobody there isn't playing it: the top of the page says "0 playing now"
    [Fact]
    public async Task AModeIsPlayedWhileSomeoneIsOn()
    {
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Status(0));
        GameModes modes = GameModes.Of([app.Get<AgentRegistry>().Get("Alpha")], app.Get<MapPictures>(), new() { ["Hot Potato"] = 60 });
        Assert.Equal(["Hot Potato", "Casual", "Surf"], modes.All.Select(m => m.Label));   // The most played first, not the empty server's
        Assert.All(modes.All, mode => Assert.Null(mode.On));
        string cards = Regex.Match(await ReadAsync("/"), "home-modes.*?</section>", RegexOptions.Singleline).Value;
        Assert.Matches(@"<b>Surf</b>\s*<small>\s*1 map\s*</small>", cards);
        string own = Body(await ReadAsync("/modes?mode=Surf"));
        Assert.Contains("30 minutes a map", own);   // Still set up as on the server that's on it
        foreach (string page in new[] { cards, Body(await ReadAsync("/modes")), own })
            Assert.DoesNotContain("Playing now", page);

        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Status(1));
        foreach (string page in new[] { "/", "/modes", "/modes?mode=Surf" })
            Assert.Single(Regex.Matches(Body(await ReadAsync(page)), "Playing now"));
    }

    // Its maps, by the names players see, when there's no description, settings or commands to show. Only then
    [Fact]
    public async Task AModeNobodyDescribedListsItsMaps()
    {
        string[] Maps(string page) => Regex.Matches(Regex.Match(page, "<ul class=\"mode-maps\">.*?</ul>", RegexOptions.Singleline).Value, "<li>(.*?)</li>").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(["aim_example", "Potato Farm"], Maps(await ReadAsync("/modes?mode=hot%20potato")));
        Assert.Empty(Maps(await ReadAsync("/modes?mode=Surf")));
        Assert.Empty(Maps(await ReadAsync("/modes?mode=Casual")));
        foreach (string line in new[] { "Hot Potato | Pass it on", "Hot Potato | | Teamwork", "Hot Potato | | | No weapons" })
        {
            Store.Change(data => data.Site.HomeModesText = line);
            try { Assert.Empty(Maps(await ReadAsync("/modes?mode=hot%20potato"))); }
            finally { Store.Change(data => data.Site.HomeModesText = ""); }
        }
        Store.Change(data => { data.Site.HomeCommands = true; data.Site.HomeCommandsText = "## Hot Potato\n!pass Pass it on"; });
        try { Assert.Empty(Maps(await ReadAsync("/modes?mode=hot%20potato"))); }
        finally { Store.Change(data => { data.Site.HomeCommands = false; data.Site.HomeCommandsText = ""; }); }
    }

    // Without one map picture (a new site) the modes have the site's pattern, not an empty box. With any, every mode has a picture
    [Fact]
    public async Task ModesLookFinishedWithoutPictures()
    {
        async Task<string> Plain() => string.Join(" ", new[] { Regex.Count(await ReadAsync("/"), "class=\"mode-card plain\""), Regex.Count(await ReadAsync("/modes"), "class=\"mode-row plain\""), Regex.Count(await ReadAsync("/modes?mode=Surf"), "class=\"mode-banner plain\"") });
        Assert.Equal("3 3 1", await Plain());
        Assert.DoesNotContain("mode-pic\"", await ReadAsync("/modes"));
        var pictures = app.Get<MapPictures>();
        string file = Path.Combine(pictures.Folder, "de_dust2.jpg");
        File.WriteAllBytes(file, [1]);
        pictures.Changed();
        try
        {
            Assert.Equal("0 0 0", await Plain());
            Assert.Equal(3, Regex.Count(await ReadAsync("/modes"), "mode-pic\""));
        }
        finally
        {
            File.Delete(file);
            pictures.Changed();
        }
    }

    [Fact]
    public async Task SearchFindsAModeByItsName()
    {
        const string link = "href=\"/modes?mode=Hot%20Potato\"";
        Assert.Contains(link, await ReadAsync("/search?q=pota"));
        string all = await ReadAsync("/search?q=game%20modes");
        Assert.Contains("href=\"/modes\"", all);
        Assert.DoesNotContain("/modes?mode=", all);   // The page that has them, not each of them
        Store.Change(data => data.Site.HomeModes = false);   // Not there to open
        Assert.DoesNotContain(link, await ReadAsync("/search?q=pota"));
    }

    // Its own address, words and picture in the link's preview, and for search engines its own address too
    [Fact]
    public async Task ASharedLinkToAModeIsAboutThatMode()
    {
        static string Meta(string page, string name) => WebUtility.HtmlDecode(Regex.Match(page, $"<meta property=\"{name}\" content=\"(.*?)\">").Groups[1].Value);
        string surf = await ReadAsync("/modes?mode=surf");
        Assert.EndsWith("/modes?mode=Surf", Meta(surf, "og:url"));
        Assert.Equal("Slide along the ramps and keep your speed all the way to the end.", Meta(surf, "og:description"));
        string potato = await ReadAsync("/modes?mode=Hot%20Potato");
        Assert.EndsWith("/modes?mode=Hot%20Potato", Meta(potato, "og:url"));
        Assert.Equal("2 maps", Meta(potato, "og:description"));
        Assert.EndsWith("/modes", Meta(await ReadAsync("/modes?mode=none"), "og:url"));

        var pictures = app.Get<MapPictures>();
        string file = Path.Combine(pictures.Folder, "surf_example.jpg");
        File.WriteAllBytes(file, [1]);
        pictures.Changed();
        Store.Change(data => { data.PublicUrl = "https://panel.example.gg"; data.Integrations["feature:search"] = true; data.Pages["modes"] = new PageName { About = "Everything we play" }; });
        try
        {
            surf = await ReadAsync("/modes?mode=Surf");
            Assert.Contains("/maps/surf_example.jpg?v=", Meta(surf, "og:image"));
            Assert.StartsWith("Slide along the ramps", Meta(surf, "og:description"));   // Not the owner's line about the whole page
            Assert.Contains("<link rel=\"canonical\" href=\"https://panel.example.gg/modes?mode=Surf\">", surf);
            string list = await ReadAsync("/modes");
            Assert.Equal("Everything we play", Meta(list, "og:description"));
            Assert.Contains("<link rel=\"canonical\" href=\"https://panel.example.gg/modes\">", list);
        }
        finally
        {
            File.Delete(file);
            pictures.Changed();
            Store.Change(data => { data.PublicUrl = ""; data.Integrations.Remove("feature:search"); data.Pages.Remove("modes"); });
        }
    }

    // One of the panel's skills has its icon whatever language the owner wrote it in and the reader has, and any other the usual one
    [Fact]
    public void ASkillHasItsIconInEveryLanguage()
    {
        foreach (var (code, _) in Lang.Languages)
            foreach (string written in new[] { "teamwork, Movement, Luck", "Gra zespołowa, ruch, Luck" })
                Assert.Equal("teamplayer fast star", Lang.In(code, () => string.Join(' ', ModeGuide.Reader("X | Y | " + written)("X")!.Skills.Select(s => s.Icon))));
        Assert.Equal("Bewegung, Luck", Lang.In("de", () => string.Join(", ", ModeGuide.Reader("X | Y | movement, Luck")("X")!.Skills.Select(s => s.Name))));
    }
}
