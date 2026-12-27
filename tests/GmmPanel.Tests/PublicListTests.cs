using System.Globalization;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Pages;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;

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

    // The Servers page congratulates nobody who's banned: the next one is player of the week, and in the top three. A ban that
    // ran out or was lifted counts for nothing
    [Fact]
    public async Task ABannedPlayerIsntPlayerOfTheWeek()
    {
        foreach (string server in new[] { "Alpha", "Beta" })
            SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), server, Lists);
        static string Best(int n) => Id(100 + n);   // Nobody the other tests ask about: a list's answer is kept a minute
        Dictionary<string, string?> Ban(int n, string status, string length) =>
            new() { ["steamid"] = Best(n), ["name"] = $"P{n}", ["created"] = "2026-01-02 10:00", ["length"] = length, ["status"] = status };
        var bans = new[] { Ban(1, "ACTIVE", "Permanent"), Ban(2, "ACTIVE", "1 day"), Ban(3, "UNBANNED", "Permanent"), Ban(4, "ACTIVE", "Permanent") };
        app.Alpha.Answers = app.Beta.Answers = command => FakeServer.Rows(bans.Where(ban => ban["steamid"] == command.Args.GetValueOrDefault("search")).ToArray());
        app.Get<IMemoryCache>().Set("home:regulars", Enumerable.Range(1, 6).Select(n => (Player: new History.PlayerRecord { SteamId = Best(n), Name = $"P{n}" }, Seconds: 3600L * (9 - n))).ToList(),
            new MemoryCacheEntryOptions { Size = 1 });
        try
        {
            app.Get<PanelStore>().Change(data => data.Site.HomePlayer = data.Site.HomeTop = true);
            string page = await app.Visitor.ReadAsync("/");
            Assert.Equal(new[] { "P2", "P3", "P5" }, Regex.Matches(page[page.IndexOf("home-top", StringComparison.Ordinal)..], @"<b>(P\d)</b>").Select(m => m.Groups[1].Value).Take(3));
            Assert.Contains($"/u/{Best(2)}", page[page.IndexOf("band-player", StringComparison.Ordinal)..]);
            Assert.DoesNotContain(Best(1), page);
        }
        finally
        {
            app.Get<IMemoryCache>().Remove("home:regulars");
            app.Get<PanelStore>().Change(data => data.Site.HomePlayer = false);
        }
    }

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

    // An old link to a page that's no longer there opens the last one, on a server's board, the panel's own and the hall of
    // fame, and never says there's nobody
    [Fact]
    public async Task APagePastTheEndIsTheLastOne()
    {
        app.Get<PanelStore>().Change(data => data.Integrations["feature:ranks"] = true);   // Another test may have left it unset
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Lists);
        app.Alpha.Answers = Ranks;
        string board = await app.Visitor.ReadAsync("/stats?show=ranks&p=99");
        Assert.Equal(Counted(26, 30), Places(board));
        Assert.Contains("Page 2 of 2", board);
        Assert.DoesNotContain("Nobody", board);
        Assert.Contains("Nothing matches", await app.Visitor.ReadAsync("/stats?show=ranks&q=nobody&p=99"));   // None at all is none
        HttpResponseMessage list = await app.Visitor.GetAsync("/stats?show=ranks&p=99&handler=List", htmx: true);
        Assert.Equal("/stats?show=ranks&p=2", list.Headers.GetValues("HX-Replace-Url").Single());

        string newest = await app.Visitor.ReadAsync("/stats?show=newest&p=99");
        Assert.DoesNotContain("No players yet", newest);
        Assert.Equal(await RowsAsync("/stats?show=newest"), Regex.Count(newest, "<tr"));

        PanelDb db = app.Get<PanelStore>().Db;
        try
        {
            db.Write((c, t) =>
            {
                for (int month = 1; month <= StatsModel.SeasonsPerPage + 1; month++)
                    PanelDb.Execute(c, t, "INSERT INTO seasons_winners (month, board, place, steamid, name, value, rank, rank_no) VALUES (@month, 'played', 1, @id, @name, 7200, '', '')",
                        ("@month", $"2020-{month:D2}"), ("@id", Id(month)), ("@name", $"Winner{month}"));
            });
            string fame = await app.Visitor.ReadAsync("/stats?show=fame&p=99");
            Assert.Contains("Winner1<", fame);
            Assert.DoesNotContain("Winner2<", fame);
        }
        finally
        {
            db.Write((c, t) => PanelDb.Execute(c, t, "DELETE FROM seasons_winners WHERE month < '2021'"));
        }

        async Task<int> RowsAsync(string url) => Regex.Count(await app.Visitor.ReadAsync(url), "<tr");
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
            Assert.True(page.IndexOf("home-modes") > page.IndexOf("home-band"));   // After the carousel, and the whole week before it
            Assert.InRange(page.IndexOf("Top players this week"), page.IndexOf("home-week"), page.IndexOf("class=\"home-band"));

            SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", modes.Replace("{\"name\":\"Casual\"", string.Concat(Enumerable.Range(1, 40).Select(n => $"{{\"name\":\"M{n}\",\"label\":\"Mode {n}\",\"maps\":[\"de_dust2\"]}},")) + "{\"name\":\"Casual\""));
            string many = Regex.Match(await app.Visitor.ReadAsync("/"), "home-modes.*?</section>", RegexOptions.Singleline).Value;
            Assert.Equal(8, Regex.Matches(many, "class=\"mode-card plain\"").Count);   // Two rows, and every one of them on their page
            Assert.Contains("href=\"/modes\"", many);
            store.Change(data => { data.Site.HomeCommands = true; data.Site.HomeCommandsText = "## Every mode\n!game Menu\n## Surf, Casual | Two of them\n!r Back"; });
            string all = await app.Visitor.ReadAsync("/modes");
            Assert.DoesNotContain("Every mode", Regex.Match(all, "<main.*</main>", RegexOptions.Singleline).Value);   // Those are on the Servers page
            var rows = Regex.Split(Regex.Match(all, "<main.*</main>", RegexOptions.Singleline).Value, "class=\"mode-row plain\"").Skip(1).ToList();
            Assert.Equal(42, rows.Count);
            string[] Typed(string part) => Regex.Matches(part, "<kbd>(.*?)</kbd>").Select(m => m.Groups[1].Value).ToArray();
            Assert.All(rows, row => Assert.Empty(Typed(row)));   // Those are on each mode's own page
            Assert.Contains("Slide along the ramps", rows[0]);
            Assert.Matches("i-fast.*Movement.*i-feather.*Air control", Regex.Replace(rows[0], "\\s+", " "));
            Assert.Contains("href=\"/server/Alpha\"", rows[0]);
            Assert.Equal(43, Regex.Matches(all, "<option value=\"[^\"]*\"[^>]*>(All modes|Surf|Casual|M\\d+)</option>").Count);

            string one = await app.Visitor.ReadAsync("/modes?mode=surf");   // The one picked, explained
            Assert.DoesNotContain("mode-row", one);
            Assert.Matches("mode-banner.*<h2>Surf</h2>.*<h2>Description</h2>.*Slide along the ramps.*<h2>Mode commands</h2>.*!r", Regex.Replace(one, "\\s+", " "));
            Assert.DoesNotContain("Every mode", one);
            Assert.Contains("<a class=\"sv-tile\" href=\"/modes?mode=Surf\"", await app.Visitor.ReadAsync("/server/Alpha"));   // Its server leads there too
            Assert.Equal(["!r"], Typed(Regex.Match(one, "<main.*</main>", RegexOptions.Singleline).Value));
            Assert.Contains("mode-row", await app.Visitor.ReadAsync("/modes?mode=none"));
            // The Servers page has what works in every mode whole, since it's only there, and six lines of a mode's own
            store.Change(data => data.Site.HomeCommandsText = "## Every mode\n" + string.Join('\n', Enumerable.Range(1, 9).Select(n => $"!all{n} Text")) + "\n## Surf\n" + string.Join('\n', Enumerable.Range(1, 9).Select(n => $"!own{n} Text")));
            string commands = Regex.Match(await app.Visitor.ReadAsync("/"), "home-commands.*?</section>", RegexOptions.Singleline).Value;
            Assert.Equal((9, 6), (Typed(commands).Count(c => c.StartsWith("!all")), Typed(commands).Count(c => c.StartsWith("!own"))));
            Assert.Contains("Commands by mode", commands);
            store.Change(data => { data.Site.HomeCommands = data.Site.HomeModes = false; data.Site.HomeCommandsText = ""; });
            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await app.Visitor.GetAsync("/modes")).StatusCode);
            Assert.DoesNotContain("/modes", await app.Visitor.ReadAsync("/server/Alpha"));   // No page to lead to
            store.Change(data => data.Site.HomeModes = true);
            SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", modes);

            // A mode without a picture of its own borrows a map's that no other mode shows
            var pictures = app.Get<MapPictures>();
            string[] files = [Path.Combine(pictures.Folder, "de_dust2.jpg"), Path.Combine(pictures.Folder, "de_nuke.jpg")];
            GameModes.Mode[] Shown() => GameModes.Of([app.Get<AgentRegistry>().Get("Alpha")], pictures, new()).All.OrderBy(m => m.Label).ToArray();
            Assert.All(Shown(), m => Assert.Null(m.Picture));
            Array.ForEach(files, file => File.WriteAllBytes(file, [1]));
            pictures.Changed();
            try
            {
                Assert.Equal([("Casual", "de_dust2"), ("Surf", "de_nuke")], Shown().Select(m => (m.Label, m.Shown)));
                Assert.Equal(["surf_example"], Shown()[1].Maps);   // Not one of its maps
                Assert.Contains("/maps/de_nuke.jpg", await app.Visitor.ReadAsync("/modes?mode=surf"));
            }
            finally { Array.ForEach(files, File.Delete); pictures.Changed(); }

            // The same order with one server
            ServerEntry beta = store.Current.Servers.Single(s => s.Name == "Beta");
            store.Change(data => { data.Servers.RemoveAll(s => s.Name == "Beta"); data.Site.HomeCommands = true; data.Site.HomeCommandsText = "## Surf\n!r Back to the start"; });
            try
            {
                string solo = await app.Visitor.ReadAsync("/");
                int[] order = new[] { "id=\"servers\"", "home-week wide", "Top maps this week", "Recent maps", "Top players this week", "class=\"home-band", "sec home-modes", "sec home-commands", "home-offers" }.Select(part => solo.IndexOf(part, StringComparison.Ordinal)).ToArray();
                Assert.DoesNotContain(-1, order);
                Assert.Equal(order.Order(), order);
                Assert.Single(Regex.Matches(solo, "class=\"sec home-modes\""));
            }
            finally { store.Change(data => { data.Servers.Add(beta); data.Site.HomeCommands = false; data.Site.HomeCommandsText = ""; }); }

            string offers = Regex.Match(page, "home-offers.*?</section>", RegexOptions.Singleline).Value;
            Assert.Contains("href=\"/stats?show=ranks\"", offers);
            store.Change(data => { data.Integrations["feature:ranks"] = false; data.Integrations["feature:vip"] = true; data.VipPerks = "## Silver | $5\nReserved slot\n## Gold | $10\nChat tag"; });
            offers = Regex.Match(await app.Visitor.ReadAsync("/"), "home-offers.*?</section>", RegexOptions.Singleline).Value;
            Assert.DoesNotContain("href=\"/missions\"", offers);
            Assert.Contains("Silver, Gold", offers);   // What the owner sells, not only what VIP is
        }
        finally { store.Change(data => { data.Integrations.Remove("feature:ranks"); data.Integrations.Remove("feature:vip"); data.VipPerks = ""; data.Site.HomePlayer = data.Site.HomeBoard = data.Site.HomeModes = data.Site.HomeOffers = false; }); }
    }

    // The same missions have one count wherever they're counted: today's, the week's one not among them
    [Fact]
    public async Task MissionsAreCountedTheSameEverywhere()
    {
        SilentPagesTests.SetStatus(app.Get<AgentRegistry>(), "Alpha", Lists.Replace("{\"id\":\"player\"", "{\"id\":\"missions\",\"label\":\"Missions\",\"search\":true},{\"id\":\"player\""));
        Dictionary<string, string?> Mission(string level, bool done) => new()
            { ["steamid"] = PanelApp.Player, ["difficulty"] = level, ["mission"] = "Example " + level, ["progress"] = done ? "5" : "1", ["target"] = "5", ["reward"] = "100", ["done"] = done ? "yes" : "" };
        app.Alpha.Answers = command => command.Args.GetValueOrDefault("list") switch
        {
            "missions" => FakeServer.Rows(Mission("easy", true), Mission("medium", false), Mission("hard", false), Mission("weekly", true)),
            "player" => FakeServer.Rows(new Dictionary<string, string?>(Ranked(1)) { ["steamid"] = PanelApp.Player }),
            _ => Ranks(command)
        };
        var store = app.Get<PanelStore>();
        store.Change(data => data.Site.HomeOffers = data.Site.HomeMissions = true);
        try
        {
            string page = await app.As(PanelApp.Player).ReadAsync("/");
            Assert.Equal(["1 / 3", "1 / 3"], Regex.Matches(page, "<span>Missions</span>.*?<small>(.*?)</small>", RegexOptions.Singleline).Select(m => m.Groups[1].Value));   // The account menu and a phone's
            Assert.Matches("<small>Missions</small><b><span class=\"pips\".*?</span>1 / 3</b>", page);
            Assert.Contains("1 of 3 done", page);
            string slide = Regex.Match(page, "Your missions.*?</ul>", RegexOptions.Singleline).Value;
            Assert.Equal(["Example easy", "Example medium", "Example hard"], Regex.Matches(slide, "<b title=\"(.*?)\"").Select(m => m.Groups[1].Value));
        }
        finally { store.Change(data => data.Site.HomeOffers = data.Site.HomeMissions = false); }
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
        Assert.Equal(["teamplayer", "star"], ModeGuide.Reader("X | Y | teamwork, Luck")("X")!.Skills.Select(s => s.Icon));
        Assert.Null(guide("Surf")!.Rules);
        Assert.Equal(["24 rounds, first to 13", "Scouts only"], ModeGuide.Reader("X | | | 24 rounds, first to 13 | Scouts only")("X")!.Rules!);
        Assert.Empty(ModeGuide.Reader("X | | |")("X")!.Rules!);
        foreach (string mode in new[] { "Gun Game", "Deathmatch FFA (Valve)", "Competitive 45°", "Wingman", "Practice Mode", "Prefire", "Retakes (Valve)", "Executes", "Awp Only", "1v1 Arenas", "Aim", "Bhop",
            "Kreedz Climbing", "Capture The Flag", "Hide N Seek", "Soccer", "Course", "Deathrun", "Minigames", "ScoutzKnivez", "One In The Chamber", "Battle Royale", "Arms Race (Valve)", "Rush" })
            Assert.True(guide(mode) is { Text.Length: > 0 }, mode);
    }

    // What a mode's cfgs set, in words: only what they say, and not what's true in name only
    [Theory]
    [InlineData("de_dust2", "mp_maxrounds=24 mp_match_can_clinch=1 mp_overtime_enable=1 mp_roundtime=5 mp_roundtime_defuse=1.92 mp_friendlyfire=1 ff_damage_reduction_bullets=0.33 mp_solid_teammates=1 mp_buytime=20 mp_free_armor=0",
        "24 rounds, first to 13|1:55 a round|Overtime on a draw|Friendly fire on|Team collision on")]
    [InlineData("de_dust2", "mp_maxrounds=15 mp_friendlyfire=1 ff_damage_reduction_bullets=0 mp_solid_teammates=2 mp_free_armor=2", "15 rounds, first to 8|Friendly fire off|Team collision off|Free armor")]
    [InlineData("aim_map", "mp_maxrounds=30 mp_match_can_clinch=0 mp_roundtime=9999 mp_buytime=0 mp_buy_anywhere=0 mp_ct_default_primary=weapon_ssg08 mp_t_default_primary=weapon_ssg08 mp_ct_default_secondary= mp_t_default_secondary= mp_weapons_allow_map_placed=0 sv_gravity=240",
        "30 rounds|No time limit|SSG 08 only|Low gravity")]
    [InlineData("surf_x", "mp_ignore_round_win_conditions=1 mp_maxrounds=99 mp_roundtime=30 mp_timelimit=30 mp_friendlyfire=false mp_respawn_on_death_ct=true mp_respawn_on_death_t=true mp_buytime=0 sv_autobunnyhopping=1 sv_airaccelerate=800 sv_falldamage_scale=0 sv_gravity=800",
        "30 minutes a map|Friendly fire off|Respawn when you die|No buying|Hold jump to bunny hop|Faster air strafing|Fall damage off")]
    [InlineData("ar_x", "mp_teammates_are_enemies=1 mp_friendlyfire=1 mp_buytime=0 mp_buy_anywhere=1 mp_randomspawn=1 sv_infinite_ammo=2 mp_damage_headshot_only=1 sv_full_alltalk=1", "Everyone for themselves|Random spawns|Buy anywhere|Headshots only|Unlimited ammo|Both teams hear each other")]
    [InlineData("aim_map", "mp_buytime=0 mp_ct_default_primary=weapon_ak47 mp_t_default_primary=weapon_ak47 mp_ct_default_secondary=weapon_deagle mp_t_default_secondary=weapon_deagle mp_weapons_allow_map_placed=0", "AK-47 and Desert Eagle only")]
    [InlineData("aim_map", "mp_buytime=0 mp_ct_default_primary=weapon_ak47 mp_t_default_primary=weapon_m4a1 mp_ct_default_secondary= mp_t_default_secondary= mp_weapons_allow_map_placed=0", "No buying")]
    [InlineData("aim_map", "mp_maxrounds=x mp_solid_teammates=", "")]
    // Retakes: the clock before the bomb is planted isn't the round's; Valve's has a buy zone everywhere and no money; 1v1: a plugin decides when you're back
    [InlineData("de_nuke", "mp_maxrounds=30 mp_match_can_clinch=0 mp_roundtime=1.92 mp_roundtime_defuse=0.25 mp_friendlyfire=0 ff_damage_reduction_bullets=0.33 mp_buytime=10 mp_buy_anywhere=1 mp_startmoney=65535", "30 rounds|Friendly fire off|Buy anywhere")]
    [InlineData("de_nuke", "mp_buytime=45 mp_buy_anywhere=1 mp_startmoney=0", "No buying")]
    [InlineData("am_x", "mp_maxrounds=40 mp_match_can_clinch=0 mp_roundtime=1 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1", "40 rounds|1:00 a round")]
    [InlineData("ar_x", "mp_maxrounds=0 mp_timelimit=10 mp_respawn_on_death_ct=1 mp_respawn_on_death_t=1 mp_buytime=0 mp_buy_anywhere=1 mp_startmoney=0", "10 minutes a map|Respawn when you die|Buy anywhere")]
    public void ModesSayHowTheyAreSetUp(string map, string set, string expected)
    {
        var rules = ModeRules.Of(set.Split(' ').Select(s => s.Split('=')).ToDictionary(s => s[0], s => s[1]), map);
        Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), rules.Select(r => r.Text));
        Assert.All(rules, r => Assert.Contains(r.Icon, IconTests.Drawn));
        Assert.Empty(ModeRules.Of(null, map));   // From an older GameModeManager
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
