using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Pages;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The public features: search engines (robots, canonical addresses, the sitemap and robots.txt), punishment presets on the
// rules (RuleBook, Offences), server locations and tags (ServerPlaces), and the Staff page with the footer's help links
public sealed class PublicFeaturesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public void Dispose() => TestFolder.Delete(_dir);

    private static PanelData Listed(string url = "https://panel.example.gg")
    {
        var data = new PanelData { PublicUrl = url };
        data.Integrations["feature:search"] = true;
        return data;
    }

    // ---------- Search engines ----------

    [Theory]
    [InlineData("https://panel.example.gg", "https://panel.example.gg")]
    [InlineData("https://Panel.Example.gg/", "https://panel.example.gg")]
    [InlineData("https://panel.example.gg:8443", "https://panel.example.gg:8443")]
    [InlineData("http://panel.example.gg", null)]
    [InlineData("https://panel.example.gg/stats", null)]
    [InlineData("https://panel.example.gg/?q=1", null)]
    [InlineData("https://user@panel.example.gg", null)]
    [InlineData("https://localhost", null)]
    [InlineData("panel.example.gg", null)]
    [InlineData("", null)]
    public void OnlyAnHttpsOriginIsAPublicAddress(string typed, string? origin) => Assert.Equal(origin, SearchEngines.Origin(typed));

    [Fact]
    public void EveryPageIsNoindexUntilTheOwnerLetsSearchEnginesIn()
    {
        var off = new PanelData { PublicUrl = "https://panel.example.gg" };   // The switch is off by default
        Assert.Equal("noindex, nofollow", SearchEngines.Robots(off, publicPage: true, signedIn: false));
        Assert.Null(SearchEngines.Canonical(off, "/rules"));
        Assert.Null(SearchEngines.Sitemap(off, statsOn: true));
        Assert.Equal("User-agent: *\nDisallow: /\n", SearchEngines.Robots(off));

        var noAddress = Listed("");   // On, but nowhere to list
        Assert.False(SearchEngines.On(noAddress));
        Assert.Equal("noindex, nofollow", SearchEngines.Robots(noAddress, publicPage: true, signedIn: false));
        Assert.Null(SearchEngines.Sitemap(noAddress, statsOn: true));
        Assert.Equal("User-agent: *\nDisallow: /\n", SearchEngines.Robots(noAddress));
    }

    [Fact]
    public void OnlyPublicPagesSeenSignedOutAreIndexed()
    {
        PanelData data = Listed();
        Assert.Equal("index, follow", SearchEngines.Robots(data, publicPage: true, signedIn: false));
        Assert.Equal("noindex, nofollow", SearchEngines.Robots(data, publicPage: true, signedIn: true));    // Anything seen signed in
        Assert.Equal("noindex, nofollow", SearchEngines.Robots(data, publicPage: false, signedIn: false));  // Profiles, bans, staff, sign in
    }

    [Fact]
    public void ThePublicPagesMarkThemselvesForIndexingAndThePrivateOnesDont()
    {
        string pages = Path.Combine(Repo(), "src", "GmmPanel", "Pages");
        foreach (string listed in new[] { "Index", "ServerInfo", "Rules", "Vip", "Missions", "Stats" })
            Assert.Contains("ViewData[\"Index\"] = true", File.ReadAllText(Path.Combine(pages, listed + ".cshtml")));
        foreach (string unlisted in new[] { "PublicProfile", "Bans", "Staff", "SignIn", "Profile", "Moderate", "Player", "Site", "Privacy", "Report" })
            Assert.DoesNotContain("ViewData[\"Index\"]", File.ReadAllText(Path.Combine(pages, unlisted + ".cshtml")));
    }

    [Fact]
    public void ACanonicalAddressUsesThePublicAddressAndTheOwnersPageNames()
    {
        PanelData data = Listed();
        data.Pages["rules"] = new PageName { Slug = "regeln" };
        Assert.Equal("https://panel.example.gg/", SearchEngines.Canonical(data, "/"));
        Assert.Equal("https://panel.example.gg/regeln", SearchEngines.Canonical(data, "/rules"));
        Assert.Equal("https://panel.example.gg/stats?show=maps", SearchEngines.Canonical(data, "/stats", "maps"));
        Assert.Equal("https://panel.example.gg/stats", SearchEngines.Canonical(data, "/stats", "<script>"));
        Assert.Equal("https://panel.example.gg/server/Arena", SearchEngines.Canonical(data, "/server/Arena", "x"));
    }

    [Fact]
    public void TheSitemapListsThePublicPagesThereAreAndEachServer()
    {
        PanelData data = Listed();
        data.Servers.Add(new ServerEntry { Name = "Retakes" });
        data.Servers.Add(new ServerEntry { Name = "Arena & Co" });
        Assert.Equal(new[] { "/", "/server/Arena%20%26%20Co", "/server/Retakes" },
            SearchEngines.Paths(data, statsOn: false).Where(p => p is "/" || p.StartsWith("/server/")));
        Assert.DoesNotContain("/rules", SearchEngines.Paths(data, statsOn: false));   // No rules written: no Rules page
        Assert.DoesNotContain("/vip", SearchEngines.Paths(data, statsOn: false));     // VIP is off by default
        Assert.DoesNotContain("/stats", SearchEngines.Paths(data, statsOn: false));

        data.Rules = "No cheats.";
        string sitemap = SearchEngines.Sitemap(data, statsOn: true)!;
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", sitemap);
        Assert.Contains("<loc>https://panel.example.gg/</loc>", sitemap);
        Assert.Contains("<loc>https://panel.example.gg/rules</loc>", sitemap);
        Assert.Contains("<loc>https://panel.example.gg/stats</loc>", sitemap);
        Assert.Contains("<loc>https://panel.example.gg/server/Arena%20%26%20Co</loc>", sitemap);
        foreach (string unlisted in new[] { "/u/", "/bans", "/staff", "/signin", "/profile", "/moderate" })
            Assert.DoesNotContain("gg" + unlisted, sitemap);
    }

    [Fact]
    public void RobotsTxtKeepsCrawlersOutOfSignedInPagesAndNamesTheSitemap()
    {
        PanelData data = Listed();
        data.Pages["store"] = new PageName { Slug = "shop" };
        string robots = SearchEngines.Robots(data);
        Assert.Contains("Disallow: /moderate\n", robots);
        Assert.Contains("Disallow: /signin\n", robots);
        Assert.Contains("Disallow: /shop\n", robots);   // The owner's name for the store
        Assert.Contains("Allow: /\n", robots);
        Assert.EndsWith("Sitemap: https://panel.example.gg/sitemap.xml\n", robots);
        Assert.DoesNotContain("Disallow: /\n", robots);
        Assert.Single(robots.Split('\n'), line => line.StartsWith("Allow: ", StringComparison.Ordinal));   // Only the line for the rest
    }

    // The line for /store covers every address that starts with it: a page of the owner's at /store-news gets a longer one of
    // its own, unless it's in neither the header nor the footer
    [Fact]
    public void RobotsTxtLetsAListedPageInWhoseAddressStartsLikeAPrivateOne()
    {
        PanelData data = Listed();
        foreach (var (id, slug, footer) in new[] { ("own-news", "store-news", true), ("own-hidden", "store-old", false), ("own-join", "join", true) })
        {
            data.OwnPages.Add(new OwnPage { Id = id, Text = "Hello" });
            data.Pages[id] = new PageName { Label = slug, Slug = slug, Header = false, Footer = footer };
        }
        string robots = SearchEngines.Robots(data);
        Assert.Contains("Disallow: /store\n", robots);
        Assert.Contains("\nAllow: /store-news\n", robots);
        Assert.DoesNotContain("store-old", robots);
        Assert.DoesNotContain("join", robots);
    }

    // ---------- Punishment presets ----------

    [Fact]
    public void ARuleCarriesItsPunishmentsAfterTheLastBar()
    {
        var rules = RuleBook.Read("## General\n[ban] No cheats, scripts or exploits. | ban 1w, 30d, permanent\n- No mic spam. | warn, mute 1h, 1d\nBe nice | to everyone");
        Assert.Equal(3, rules.Count);
        Assert.Equal("[ban] No cheats, scripts or exploits.", rules[0].Text);
        Assert.Equal(new[] { new RuleBook.Step("ban", 10080), new RuleBook.Step("ban", 43200), new RuleBook.Step("ban", 0) }, rules[0].Steps);
        Assert.Equal(new[] { new RuleBook.Step("warn", -1), new RuleBook.Step("mute", 60), new RuleBook.Step("mute", 1440) }, rules[1].Steps);
        Assert.Equal("Be nice | to everyone", rules[2].Text);   // Not an action after the bar: words
        Assert.Empty(rules[2].Steps);
        Assert.Equal(2, rules[1].Number);
    }

    // MOTDManager's rules.md pasted in: its own numbers go, and a "! " line is a warning, not a rule to cite
    [Fact]
    public void AWarningIsntARule()
    {
        const string text = "## [shield] Rules\n1. No cheats | ban 1w\n2) No spam\n! You can be banned.\n! Admins decide.\n## More\n3 strikes and you're out";
        Assert.Equal(new[] { "No cheats", "No spam", "3 strikes and you're out" }, RuleBook.Read(text).Select(r => r.Text));
        var parts = RulesModel.ParseRules(text);
        Assert.Equal(new[] { "You can be banned.", "Admins decide." }, parts[0].Warnings);
        Assert.Empty(parts[1].Warnings);
        Assert.Equal(new[] { "1. Pay", "! Now" }, RulesModel.Parse("1. Pay\n! Now")[0].Rules);   // The VIP and Privacy pages: only words
    }

    // The Rules page never shows a rule's punishments, even ones staff mistyped; words after a bar stay
    [Theory]
    [InlineData("No cheats. | ban 1w, 30d, permanent", "No cheats.")]
    [InlineData("No cheats. | ban 1x", "No cheats.")]
    [InlineData("No cheats | bann 1d", "No cheats")]
    [InlineData("No cheats | wran, mute 1h", "No cheats")]
    [InlineData("No cheats | kik, ban 1d", "No cheats")]
    [InlineData("No cheats | Banned 1 day", "No cheats")]
    [InlineData("No cheats | ban: 1w", "No cheats")]
    [InlineData("No cheats | bann", "No cheats")]
    [InlineData("No cheats | 1d, 1w, permanent", "No cheats")]
    [InlineData("Be nice | to everyone", "Be nice | to everyone")]
    [InlineData("No mic spam.", "No mic spam.")]
    [InlineData("Pauses | 5m", "Pauses | 5m")]
    [InlineData("Idle players | after 5m", "Idle players | after 5m")]
    [InlineData("No camping | bank, banana", "No camping | bank, banana")]
    [InlineData("Weapons | pick 1", "Weapons | pick 1")]
    [InlineData("Ping | max 100", "Ping | max 100")]
    [InlineData("Appeals | bans can be lifted, once", "Appeals | bans can be lifted, once")]
    [InlineData("Rules |", "Rules |")]
    public void TheRulesPageLeavesThePunishmentsOut(string line, string shown) => Assert.Equal(shown, RulesModel.Shown(line));

    [Fact]
    public void LaterOffencesTakeTheNextStepAndTheLastRepeats()
    {
        RuleBook.Rule rule = RuleBook.Read("No cheats | warn, ban 1d, 1w")[0];
        Assert.Equal(new RuleBook.Step("warn", -1), RuleBook.Next(rule, 0));
        Assert.Equal(new RuleBook.Step("ban", 1440), RuleBook.Next(rule, 1));
        Assert.Equal(new RuleBook.Step("ban", 10080), RuleBook.Next(rule, 2));
        Assert.Equal(new RuleBook.Step("ban", 10080), RuleBook.Next(rule, 9));
        Assert.Null(RuleBook.Next(RuleBook.Read("Be nice")[0], 0));
    }

    [Theory]
    [InlineData("ban 1d", null)]
    [InlineData("kick, ban 2h, 3d, perm", null)]
    [InlineData("ban", "needs a length")]
    [InlineData("warn 1d", "has no length")]
    [InlineData("ban 1 day", "action and a length")]
    [InlineData("ban 3x", "isn't a length")]
    [InlineData("bann 1d", "bann isn't an action. Use ban, mute, gag, silence, warn, kick.")]
    [InlineData("ban 1d, 2d, 3d, 4d, 5d, 6d, 7d", "Up to 6 steps")]
    public void SiteSettingsRefusesPunishmentsThatDontRead(string preset, string? problem)
    {
        string? found = RuleBook.Problem("Be nice.\nNo cheats | " + preset);
        if (problem == null)
            Assert.Null(found);
        else
        {
            Assert.StartsWith("Rule 2 can't be saved.", found);
            Assert.Contains(problem, found);
        }
    }

    [Theory]
    [InlineData("30m", 30)]
    [InlineData("2h", 120)]
    [InlineData("1d", 1440)]
    [InlineData("1w", 10080)]
    [InlineData("permanent", 0)]
    [InlineData("0", 0)]
    [InlineData("0d", null)]
    [InlineData("99999999w", null)]
    public void LengthsReadAsMinutes(string length, int? minutes) => Assert.Equal(minutes, RuleBook.Minutes(length));

    [Fact]
    public void TheReasonNamesTheRuleInPlainWordsCS2SimpleAdminTakes()
    {
        RuleBook.Rule rule = RuleBook.Read("Be nice.\n[ban] No **cheats**; see [the list](https://example.gg) \"now\" | ban 1d")[1];
        Assert.Equal("Rule 2 · No cheats, see the list 'now'", RuleBook.Reason(rule, "en"));
        Assert.Equal("Regel 2 · No cheats, see the list 'now'", RuleBook.Reason(rule, "de"));
        string reason = RuleBook.Reason(RuleBook.Read(new string('x', 300) + " | ban 1d")[0], "en");
        Assert.Equal(RuleBook.MaxReason, reason.Length);
        Assert.Null(GmmPanel.Commands.CommandCatalog.TextProblem(RuleBook.Reason(rule, "en"), 128, "The reason", allowEmpty: true));
    }

    [Theory]
    [InlineData("Rule 4 · No cheats", 4)]
    [InlineData("cheating (rule #3)", 3)]
    [InlineData("Regel 2 · Kein Spam", 2)]
    [InlineData("Правило 5 · Без читов", 5)]
    [InlineData("Rule 40 · too far", null)]
    [InlineData("Rulebook 4", null)]
    [InlineData("Spam", null)]
    public void APublicReasonLinksToTheRuleItNames(string reason, int? number) =>
        Assert.Equal(number, RuleBook.Cited(reason, rules: 10)?.Number);

    [Fact]
    public void ACitationKnowsWhereItIsInTheReason()
    {
        var cited = RuleBook.Cited("Banned for rule 3, twice", 5)!.Value;
        Assert.Equal("rule 3", "Banned for rule 3, twice".Substring(cited.Start, cited.Length));
    }

    [Fact]
    public void OffencesCountByTheRulesWordsSoAMovedRuleKeepsItsCount()
    {
        var store = new PanelStore(_dir);
        var offences = new Offences(store);
        const string player = "76561198000000001";
        RuleBook.Rule cheats = RuleBook.Read("No cheats | ban 1d, 1w, permanent")[0];
        Assert.Equal(new RuleBook.Step("ban", 1440), RuleBook.Next(cheats, offences.Counts(player).GetValueOrDefault(cheats.Key)));
        offences.Add(player, cheats, "ban", 1440, "76561198000000002", "Mod", "Arena");
        offences.Add("76561198000000003", cheats, "ban", 1440, "76561198000000002", "Mod", "Arena");

        // The owner adds a rule above it: same words, new number, same count
        RuleBook.Rule moved = RuleBook.Read("Be nice.\n[ban] No *cheats* | ban 1d, 1w, permanent")[1];
        Assert.Equal(2, moved.Number);
        Assert.Equal(1, new Offences(store).Counts(player)[moved.Key]);
        Assert.Equal(new RuleBook.Step("ban", 10080), RuleBook.Next(moved, offences.Counts(player)[moved.Key]));
        Offences.Offence first = Assert.Single(offences.For(player));
        Assert.Equal(("ban", 1440, 1, "Arena"), (first.Action, first.Minutes, first.RuleNumber, first.Server));
    }

    [Fact]
    public void AFormPicksOnlyARuleWithPunishments()
    {
        var data = new PanelData { Rules = "Be nice.\nNo cheats | ban 1d" };
        Assert.Null(Offences.Pick(data, "1"));
        Assert.Equal(2, Offences.Pick(data, "2")?.Number);
        Assert.Null(Offences.Pick(data, "3"));
        Assert.Null(Offences.Pick(data, "x"));
    }

    // ---------- Server location and tags ----------

    [Fact]
    public void TheLocationFilterShowsWithServersInTwoOrMorePlaces()
    {
        Assert.False(ServerPlaces.Filters(servers: 1, places: 1));
        Assert.False(ServerPlaces.Filters(servers: 4, places: 1));
        Assert.True(ServerPlaces.Filters(servers: 2, places: 2));
        var servers = new[] { new ServerEntry { Name = "A", Location = "US" }, new ServerEntry { Name = "B", Location = "eu" }, new ServerEntry { Name = "C", Location = "eu" }, new ServerEntry { Name = "D" } };
        Assert.Equal(new[] { "eu", "US" }, ServerPlaces.Used(servers).Select(p => p.Id));   // The list's order: regions, then countries
        Assert.Equal(new[] { "B", "C" }, servers.Where(s => ServerPlaces.In(s, "eu")).Select(s => s.Name));
        Assert.Equal(4, servers.Count(s => ServerPlaces.In(s, "")));
    }

    [Fact]
    public void ModeTabsShowFromSixServersWithTwoModes()
    {
        Assert.False(ServerPlaces.ModeTabs(servers: 5, modes: 3));
        Assert.False(ServerPlaces.ModeTabs(servers: 8, modes: 1));
        Assert.True(ServerPlaces.ModeTabs(servers: 6, modes: 2));
    }

    [Fact]
    public void TagsAreTrimmedWithoutDoublesAndLimited()
    {
        var (tags, problem) = ServerPlaces.Tags(" Competitive ,128  tick, competitive,, Retakes ");
        Assert.Null(problem);
        Assert.Equal(new[] { "Competitive", "128 tick", "Retakes" }, tags);
        Assert.NotNull(ServerPlaces.Tags("a, b, c, d, e, f").Problem);
        Assert.NotNull(ServerPlaces.Tags("a \"quoted\" tag").Problem);
        Assert.NotNull(ServerPlaces.Tags(new string('x', ServerPlaces.MaxTag + 1)).Problem);
        Assert.Empty(ServerPlaces.Tags("").Tags);
    }

    // ---------- Staff page and help ----------

    [Fact]
    public void StaffAreListedOnlyOnceTheyChooseAndTheChoiceIsKept()
    {
        var store = new PanelStore(_dir);
        var prefs = new UserPrefs(store, NullLogger<UserPrefs>.Instance);
        const string admin = "76561198000000010", mod = "76561198000000011";
        Assert.False(prefs.ListsStaff(admin));
        Assert.Empty(prefs.ListedStaff());
        prefs.SetListsStaff(mod, true);
        prefs.SetListsStaff(admin, true);
        Assert.Equal(new[] { admin, mod }, new UserPrefs(store, NullLogger<UserPrefs>.Instance).ListedStaff());
        prefs.SetListsStaff(admin, false);
        Assert.Equal(new[] { mod }, prefs.ListedStaff());
        Assert.False(new UserPrefs(store, NullLogger<UserPrefs>.Instance).ListsStaff(admin));
    }

    [Fact]
    public void TheStaffPageShowsStaffOnlyHighestRoleFirst()
    {
        var admin = new Access(true, false, new HashSet<string> { "@css/root" }, new List<string>());
        var moderator = new Access(true, false, new HashSet<string> { "@css/ban", "@css/kick" }, new List<string>());
        var vip = new Access(true, false, new HashSet<string> { "@css/vip" }, new List<string>(), vip: true);
        var picked = StaffModel.Pick(new[]
        {
            ("1", "zed", moderator), ("2", "Bea", admin), ("3", "Vic", vip), ("4", "Amy", moderator), ("5", "Gone", Access.Visitor)
        });
        Assert.Equal(new[] { "Bea", "Amy", "zed" }, picked.Select(m => m.Name));
        Assert.Equal(("Admin", "admin"), (picked[0].Role, picked[0].RoleClass));
        Assert.Equal("Moderator", picked[1].Role);
    }

    // Grouped by role as Discord's member list: admin roles first, a group's most immune member next (#owner over #admin)
    [Fact]
    public void TheStaffPageGroupsByRoleHighestFirst()
    {
        Access As(string group, int immunity, params string[] flags) => new(true, false, flags.ToHashSet(), new List<string> { group }, immunity);
        var groups = StaffModel.Group(StaffModel.Pick(new[]
        {
            ("1", "zed", As("#moderator", 10, "@css/kick")), ("2", "Bea", As("#admin", 50, "@css/changemap")), ("3", "Cal", As("#owner", 99, "@css/changemap")),
            ("4", "Amy", As("#moderator", 20, "@css/kick")), ("5", "Al", As("#admin", 50, "@css/changemap"))
        }));
        Assert.Equal(new[] { "Owner", "Admin", "Moderator" }, groups.Select(g => g.Role));
        Assert.Equal(new[] { "Al", "Bea" }, groups[1].Members.Select(m => m.Name));
        Assert.Equal(new[] { "Amy", "zed" }, groups[2].Members.Select(m => m.Name));
    }

    [Fact]
    public void HelpLinksKeepOneOrderAndShowWhatsThere()
    {
        var data = new PanelData();
        data.Integrations["feature:reports"] = false;
        data.Integrations["feature:appeals"] = false;
        Assert.Empty(LayoutModel.Helps(data));   // No rules written, no reports, appeals or staff page

        data.Rules = "Be nice.";
        data.Integrations["feature:reports"] = true;
        data.Integrations["feature:appeals"] = true;
        data.Integrations["feature:staff"] = true;
        data.Links.Add(new LinkEntry { Label = "Twitter", Url = "https://example.gg/x", Icon = "link" });
        data.Links.Add(new LinkEntry { Label = "Join us", Url = "https://discord.gg/example", Icon = "discord" });
        var help = LayoutModel.Helps(data);
        Assert.Equal(new[] { "/rules", "/report", "/profile?tab=tickets", "/staff" }, help.Select(h => h.Href));   // Discord: the Community icon
        Assert.All(help, h => Assert.False(h.External));

        // The owner's own name for one, and one taken out: the others keep their order
        data.Pages["appeal"] = new PageName { Label = "Unban me" };
        data.Pages["report"] = new PageName { Footer = false };
        Assert.Equal(new[] { "/rules", "/profile?tab=tickets", "/staff" }, LayoutModel.Helps(data).Select(h => h.Href));
        Assert.Equal("Unban me", LayoutModel.Helps(data)[1].Label);
    }

    internal static string Repo()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "GmmPanel.slnx")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("GmmPanel.slnx not found above the test's folder.");
    }
}
