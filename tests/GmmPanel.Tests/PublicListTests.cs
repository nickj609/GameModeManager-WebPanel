using System.Globalization;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// The public lists: a K4 board without the players who hide their profile, a plugin's times on the panel's clock, what the
// search box promises, and names in capitals
[Collection(AloneCollection.Name)]
public sealed class PublicListTests(PanelApp app) : IClassFixture<PanelApp>
{
    private const string Lists = """
        {"players":1,"maxPlayers":10,"map":{"name":"de_dust2"},"roster":[],"data":[
          {"id":"k4system","name":"K4-System","available":true,"database":"0A1B2C3D4E5F","lists":[
            {"id":"ranks","label":"Ranks","search":true},{"id":"player","label":"Rank","search":true}]},
          {"id":"simpleadmin","name":"CS2-SimpleAdmin","available":true,"lists":[
            {"id":"bans","label":"Bans","search":true,"flag":"@css/ban","filters":["active","all"],"actions":[]}]}]}
        """;

    // Thirty players, P1 with the most points
    private const int Everyone = 30;
    private static string Id(int n) => (76561198000001000 + n).ToString(CultureInfo.InvariantCulture);
    private static Dictionary<string, string?> Ranked(int n) => new()
    {
        ["place"] = n.ToString(CultureInfo.InvariantCulture), ["name"] = $"P{n}", ["steamid"] = Id(n), ["rank"] = "Gold", ["points"] = ((Everyone + 1 - n) * 100).ToString("N0", CultureInfo.InvariantCulture)
    };

    private static ResultMessage Ranks(CommandMessage command)
    {
        int page = int.TryParse(command.Args.GetValueOrDefault("page"), out int asked) ? asked : 1;
        string search = command.Args.GetValueOrDefault("search") ?? "";
        var found = Enumerable.Range(1, Everyone).Where(n => search.Length == 0 || Id(n) == search || $"P{n}".StartsWith(search, StringComparison.Ordinal)).ToList();
        return new()
        {
            Ok = true, Message = "",
            Data = new DataPage
            {
                Columns = new() { new() { Key = "place", Label = "#", Kind = "number" }, new() { Key = "name", Label = "Player" }, new() { Key = "steamid", Label = "SteamID", Kind = "steamid" }, new() { Key = "rank", Label = "Rank" }, new() { Key = "points", Label = "Points", Kind = "number" } },
                Rows = found.Skip((page - 1) * 25).Take(25).Select(Ranked).ToList(), Page = page, PageSize = 25, Total = found.Count
            }
        };
    }

    private static IEnumerable<string> Places(string page) => Regex.Matches(page, @"place-col[^""]*"">([\d,]+)<").Select(m => m.Groups[1].Value);
    private static IEnumerable<string> Counted(int from, int to) => Enumerable.Range(from, to - from + 1).Select(n => n.ToString(CultureInfo.InvariantCulture));

    [Fact]
    public async Task APlayerWhoHidesLeavesNoGapOnABoard()
    {
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Lists);
        app.Alpha.Answers = Ranks;
        var prefs = app.Get<UserPrefs>();
        try
        {
            prefs.SetHidden(Id(1), true);   // The leader
            prefs.SetHidden(Id(4), true);
            string board = await app.Visitor.ReadAsync("/stats?show=ranks");

            // The podium: the best three shown, each on the step and in the medal of the place it says
            Assert.Equal(new[] { ("1", "gold", "1", "P2"), ("2", "silver", "2", "P3"), ("3", "bronze", "3", "P5") },
                Regex.Matches(board, @"<li class=""pod pod-(\d) medal (\w+)"">.*?</svg>(\d+)</span>.*?<b class=""pod-name"">(\w+)</b>", RegexOptions.Singleline).Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value)));
            // Nothing says someone's missing: places in a row, the bars against the best shown, the count of who's shown
            Assert.Equal(Counted(1, 23), Places(board));
            Assert.Contains("""<rect width="100" height="3"/>""", board);
            Assert.Contains("28 in all", board);
            Assert.DoesNotContain(Id(1), board);
            Assert.DoesNotContain(Id(4), board);

            string next = await app.Visitor.ReadAsync("/stats?show=ranks&p=2");
            Assert.Equal(Counted(24, 28), Places(next));
            Assert.Contains("28 in all", next);
            string found = await app.Visitor.ReadAsync("/stats?show=ranks&q=P5");
            Assert.Equal("3", Assert.Single(Places(found)));
            Assert.Contains("1 in all", found);
            Assert.Contains("Nothing matches", await app.Visitor.ReadAsync("/stats?show=ranks&q=" + Id(1)));

            // Their profile says the same place
            Assert.Equal("3", (await app.Get<Ranks>().OfAsync(Id(5)))?.Place);
        }
        finally
        {
            prefs.SetHidden(Id(1), false);
            prefs.SetHidden(Id(4), false);
        }
        Assert.Equal("5", (await app.Get<Ranks>().OfAsync(Id(5)))?.Place);   // Nobody hides: K4's own
    }

    // A ban made at 23:30 UTC on 9 March, a panel in Tokyo (nine hours on, all year)
    [Fact]
    public async Task APluginsTimesAreOnThePanelsClock()
    {
        string tokyo = new[] { "Asia/Tokyo", "Tokyo Standard Time" }.First(id => PanelTime.Find(id) != null);
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Lists);
        app.Alpha.Answers = _ => new()
        {
            Ok = true, Message = "",
            Data = new DataPage
            {
                Columns = new() { new() { Key = "name", Label = "Player" }, new() { Key = "steamid", Label = "SteamID", Kind = "steamid" }, new() { Key = "created", Label = "Issued", Kind = "time" }, new() { Key = "length", Label = "Length" }, new() { Key = "status", Label = "Status", Kind = "status" } },
                Rows = new() { new() { ["name"] = "Casey", ["steamid"] = Id(1), ["created"] = "2025-03-09 23:30", ["length"] = "1 hour", ["status"] = "ACTIVE" } }, Page = 1, PageSize = 25, Total = 1
            }
        };
        var store = app.Get<PanelStore>();
        string before = store.Current.Site.TimeZone;
        store.Change(data => data.Site.TimeZone = tokyo);
        try
        {
            string bans = await app.Visitor.ReadAsync("/bans");
            // The exact time on hover, on the panel's clock as every other time; what a script reads says it's UTC
            Assert.Matches(@"<td class=""time"" title=""[^""]*08:30[^""]*""><time datetime=""2025-03-09T23:30:00Z"">", bans);
            // The pop-up: issued and ended, both on that clock
            Assert.Contains("Mar 10 2025, 08:30", bans);
            Assert.Contains("Mar 10 2025, 09:30", bans);
            Assert.DoesNotContain("23:30\"", bans);
            // Staff's file of the list too
            string file = await app.As(PanelApp.Owner).ReadAsync("/moderate?server=Alpha&handler=Export&source=simpleadmin&list=bans&format=csv");
            Assert.Contains("08:30", file);
            Assert.DoesNotContain("23:30", file);
        }
        finally { store.Change(data => data.Site.TimeZone = before); }
    }

    // The Servers page's other parts: the board's first three beside the player of the week, with arrows; the modes with
    // the one being played first; and a card for each feature that's on
    [Fact]
    public async Task TheServersPageShowsTheBoardTheModesAndTheOffers()
    {
        string modes = Lists.Replace("\"roster\":[]", """ "roster":[],"mode":{"name":"Surf","label":"Surf"},"modes":[{"name":"Casual","label":"Casual","maps":["de_dust2","de_nuke"]},{"name":"Surf","label":"Surf","maps":["surf_example"]}] """);
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", modes);
        app.Alpha.Answers = Ranks;
        var store = app.Get<PanelStore>();
        store.Change(data => { data.Site.HomePlayer = data.Site.HomeBoard = data.Site.HomeModes = data.Site.HomeOffers = true; });
        try
        {
            string page = await app.Visitor.ReadAsync("/");
            string board = Regex.Match(page, "band-slide band-list.*?</ol>", RegexOptions.Singleline).Value;
            Assert.Equal(["P1", "P2", "P3"], Regex.Matches(board, "<b>(.*?)</b>").Select(m => m.Groups[1].Value));
            Assert.Contains("3,000 points", board);
            Assert.DoesNotContain("band-arrow", page);   // Nobody has played this week: one slide, nothing to turn
            Assert.Single(Regex.Matches(page, "class=\"band-slide [a-z-]+ on\""));

            string cards = Regex.Match(page, "home-modes.*?</section>", RegexOptions.Singleline).Value;
            Assert.Equal(["Surf", "Casual"], Regex.Matches(cards, "<b>(.*?)</b>").Select(m => m.Groups[1].Value));
            Assert.Contains("2 modes, 4 maps", cards);   // Beta plays Casual too, on a map of its own
            Assert.Contains("href=\"/modes?mode=Surf\"", cards);
            Assert.True(page.IndexOf("home-modes") > page.IndexOf("home-band"));   // After the carousel; in the list's place with one server

            SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", modes.Replace("{\"name\":\"Casual\"", string.Concat(Enumerable.Range(1, 40).Select(n => $"{{\"name\":\"M{n}\",\"label\":\"Mode {n}\",\"maps\":[\"de_dust2\"]}},")) + "{\"name\":\"Casual\""));
            string many = Regex.Match(await app.Visitor.ReadAsync("/"), "home-modes.*?</section>", RegexOptions.Singleline).Value;
            Assert.Equal(8, Regex.Matches(many, "class=\"mode-card\"").Count);   // Two rows, and every one of them on their page
            Assert.Contains("href=\"/modes\"", many);
            store.Change(data => { data.Site.HomeCommands = true; data.Site.HomeCommandsText = "## Every mode\n!game Menu\n## Surf, Casual | Two of them\n!r Back"; });
            string all = await app.Visitor.ReadAsync("/modes");
            Assert.DoesNotContain("Every mode", Regex.Match(all, "<main.*</main>", RegexOptions.Singleline).Value);   // Those are on the Servers page
            var rows = Regex.Split(Regex.Match(all, "<main.*</main>", RegexOptions.Singleline).Value, "class=\"mode-row\"").Skip(1).ToList();   // Each with only the commands of its own
            Assert.Equal(42, rows.Count);
            string[] Typed(string part) => Regex.Matches(part, "<kbd>(.*?)</kbd>").Select(m => m.Groups[1].Value).ToArray();
            Assert.All(rows.Take(2), row => Assert.Equal(["!r"], Typed(row)));
            Assert.All(rows.Skip(2), row => Assert.Empty(Typed(row)));
            Assert.Contains("Slide along the ramps", rows[0]);
            Assert.Contains("Movement · Air control", System.Net.WebUtility.HtmlDecode(rows[0]));
            Assert.Contains("href=\"/server/Alpha\"", rows[0]);
            Assert.Equal(43, Regex.Matches(all, "<option value=\"[^\"]*\"[^>]*>(All modes|Surf|Casual|M\\d+)</option>").Count);

            string one = await app.Visitor.ReadAsync("/modes?mode=surf");   // The one picked, explained
            Assert.DoesNotContain("mode-row", one);
            Assert.Matches("mode-banner.*<h2>Surf</h2>.*<h2>About</h2>.*Slide along the ramps.*<h2>Chat commands</h2>.*!r", Regex.Replace(one, "\\s+", " "));
            Assert.DoesNotContain("Every mode", one);
            Assert.Contains("mode-row", await app.Visitor.ReadAsync("/modes?mode=none"));
            store.Change(data => { data.Site.HomeCommands = data.Site.HomeModes = false; data.Site.HomeCommandsText = ""; });
            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await app.Visitor.GetAsync("/modes")).StatusCode);
            store.Change(data => data.Site.HomeModes = true);
            SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", modes);

            // With one server, its modes are right under it, before the carousel, and only there
            ServerEntry beta = store.Current.Servers.Single(s => s.Name == "Beta");
            store.Change(data => data.Servers.RemoveAll(s => s.Name == "Beta"));
            try
            {
                string solo = await app.Visitor.ReadAsync("/");
                Assert.True(solo.IndexOf("id=\"servers\"") < solo.IndexOf("home-modes") && solo.IndexOf("home-modes") < solo.IndexOf("home-band"));
                Assert.Single(Regex.Matches(solo, "class=\"sec home-modes\""));
            }
            finally { store.Change(data => data.Servers.Add(beta)); }

            string offers = Regex.Match(page, "home-offers.*?</section>", RegexOptions.Singleline).Value;
            Assert.Contains("href=\"/stats?show=ranks\"", offers);
            store.Change(data => data.Integrations["feature:ranks"] = false);
            Assert.DoesNotContain("href=\"/missions\"", Regex.Match(await app.Visitor.ReadAsync("/"), "home-offers.*?</section>", RegexOptions.Singleline).Value);
        }
        finally { store.Change(data => { data.Integrations.Remove("feature:ranks"); data.Site.HomePlayer = data.Site.HomeBoard = data.Site.HomeModes = data.Site.HomeOffers = false; }); }
    }

    // A group of commands goes with the modes its title names, the exact name first; one that names none is for every mode
    [Fact]
    public void CommandsFindTheirModes()
    {
        var modes = new[] { ("Surf", 60), ("Surf Easy", 0), ("KZ", 900), ("Retakes", 5000), ("Aim", 9000) }.Select(m => new GameModes.Mode(m.Item1, [], Played: m.Item2)).ToList();
        var groups = CommandGroup.Read("## VIP\n!v\n## surf, Bhop\n!b\n## Surf Easy / KZ\n!c\n## Aim\nOnly words\n## Alle Modi\n!a");
        Assert.Equal(["", "Surf", "Surf Easy KZ", "Aim", ""], GameModes.Grouped(groups, modes).Select(g => string.Join(' ', g.Modes.Select(m => m.Label))));
        // The Servers page has room for a few: what works everywhere (in any language), then the most played modes' first
        Assert.Equal(["Alle Modi", "Surf Easy / KZ", "surf, Bhop", "VIP", "Aim"], GameModes.MostPlayed(groups, modes).Select(g => g.Title));
    }

    // What a mode is: the panel's words for the usual ones, whatever a server adds to the name, and the owner's before those
    [Fact]
    public void ModesSayWhatTheyAre()
    {
        var guide = ModeGuide.Reader("Battle Ball | Get the ball in | Teamwork, Aim\nSurf, KZ | Ours\nCasual |\n| nothing");
        Assert.Equal(("Get the ball in", 2), (guide("battle  ball")!.Text, guide("Battle Ball")!.Skills.Count));
        Assert.Equal(("Ours", "Ours", ""), (guide("Surf")!.Text, guide("KZ (Easy)")!.Text, guide("Casual (1.6)")!.Text));
        Assert.Null(guide("Aimless"));
        foreach (string mode in new[] { "Gun Game", "Deathmatch FFA (Valve)", "Competitive 45°", "Wingman", "Practice Mode", "Prefire", "Retakes (Valve)", "Executes", "Awp Only", "1v1 Arenas", "Aim", "Bhop",
            "Kreedz Climbing", "Capture The Flag", "Hide N Seek", "Soccer", "Course", "Deathrun", "Minigames", "ScoutzKnivez", "One In The Chamber", "Battle Royale", "Arms Race (Valve)", "Rush" })
            Assert.True(guide(mode) is { Text.Length: > 0 }, mode);
    }

    // A public profile says while a ban is active, with a link to it; not once it's over, for someone else's, or on a hidden profile
    [Fact]
    public async Task AProfileSaysWhileABanIsActive()
    {
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Lists);
        ResultMessage Bans(CommandMessage command)
        {
            if (command.Args.GetValueOrDefault("list") != "bans")
                return Ranks(command);
            string id = command.Args.GetValueOrDefault("search") ?? "";
            var ban = new Dictionary<string, string?> { ["name"] = "Someone", ["steamid"] = id == Id(4) ? Id(9) : id, ["created"] = id == Id(3) ? "2025-03-09 23:30" : DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), ["length"] = id == Id(2) ? "Permanent" : "1 hour", ["status"] = "ACTIVE" };
            return FakeServer.Rows(ban);
        }
        app.Alpha.Answers = Bans;

        string page = await app.Visitor.ReadAsync("/u/" + Id(1));
        Assert.Matches($"<a class=\"role-tag banned-tag\" href=\"/bans\\?q={Id(1)}\"", page);
        Assert.Contains("banned-tag", await app.Visitor.ReadAsync("/u/" + Id(2)));
        Assert.DoesNotContain("banned-tag", await app.Visitor.ReadAsync("/u/" + Id(3)));
        Assert.DoesNotContain("banned-tag", await app.Visitor.ReadAsync("/u/" + Id(4)));
        app.Get<UserPrefs>().SetHidden(Id(1), true);
        try { Assert.DoesNotContain("banned-tag", await app.Visitor.ReadAsync("/u/" + Id(1))); }
        finally { app.Get<UserPrefs>().SetHidden(Id(1), false); }
    }

    // The search box promises players only to who it finds them for
    [Fact]
    public async Task SearchPromisesPlayersToStaffOnly()
    {
        foreach (PanelApp.Person person in new[] { app.Visitor, app.As(PanelApp.Player) })
        {
            string page = await person.ReadAsync("/");
            Assert.Contains("placeholder=\"Search pages and servers\"", page);
            Assert.DoesNotContain("Search pages, servers, players", page);
        }
        Assert.Contains("placeholder=\"Search pages, servers, players\"", await app.As(PanelApp.Owner).ReadAsync("/"));
    }

    // CSS capitals follow the element's language: by Turkish rules "Production" is "PRODUCT\u0130ON"
    [Fact]
    public async Task AServersNameIsInCapitalsByItsOwnRules()
    {
        string page = await app.Visitor.ReadAsync("/server/Alpha");
        Assert.Matches(@"<h1 lang=""en""[^>]*>Alpha</h1>", page);
        Assert.Matches(@"<b lang=""en"">", page);   // The footer's site name
        Assert.Contains("<span class=\"logo-sub\" lang=\"en\">", page);
    }
}
