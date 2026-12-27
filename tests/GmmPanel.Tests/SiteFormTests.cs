using System.Net;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// Site settings' forms, saved as the owner from the real pages: what a form sends is kept, and what it doesn't have stays
// as it was. Setup's "Make it yours" posts to the same handlers with fewer fields
[Collection(AloneCollection.Name)]
public sealed class SiteFormTests(PanelApp app) : IClassFixture<PanelApp>
{
    private PanelApp.Person Owner => app.As(PanelApp.Owner);
    private SiteLook Look => app.Get<PanelStore>().Current.Site;

    // Every setting of the look away from its default, so one put back by a form that doesn't have it shows
    private void Decorate()
    {
        string pictures = app.Get<Backgrounds>().Folder;
        File.WriteAllBytes(Path.Combine(pictures, "harbour.png"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]);
        app.Get<PanelStore>().Change(data => data.Site = new SiteLook
        {
            Name = "Example.gg", Sub = "Community servers", Footer = "Example.gg since 2020", HomeBanner = true, HomeBannerPicture = "home-banner.png", Tagline = "Since 2020", HomePlayer = true, HomeBoard = true, HomeMissions = true, HomeModes = true, HomeModesText = "Surf | Ours | Aim", HomeCommands = true, HomeCommandsText = "## Surf | Timers\n!r Restart", HomeOffers = true, HomeTop = false, HomeNew = false, HomePlayerBackground = "own:harbour.png", Accent = "#c0392b", Warn = "#e0a030", Bars = "#101014",
            BarsLight = "#f0f0f0", BarsOpacity = 85, PageOpacity = 75, Surface = "#1a1a20", Page = "#121216", Font = "barlow", LogoHeight = 40,
            Pattern = "grid", PatternStrength = 9, Radius = 4, Background = "own:harbour.png", Banner = "own:harbour.png", ServerMaps = false,
            Motion = false, Dim = 30, Language = "de", TimeZone = "Europe/Berlin", Theme = "dark"
        });
    }

    // Saved: back to the page, not the page again with why it wasn't
    private static async Task SavedAsync(Task<HttpResponseMessage> answer)
    {
        HttpResponseMessage page = await answer;
        string body = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.True(page.StatusCode == HttpStatusCode.Redirect, $"{(int)page.StatusCode}: {System.Text.RegularExpressions.Regex.Match(body, "role=\"alert\">.*?<span>(.*?)</span>").Groups[1].Value}");
    }

    private static string Json(object value) => System.Text.Json.JsonSerializer.Serialize(value);

    [Fact]
    public async Task SetupsLookFormChangesOnlyWhatItAsksFor()
    {
        Decorate();
        var form = new PageForm(await Owner.ReadAsync("/setup?step=look"), "handler=Site");

        await SavedAsync(Owner.PostAsync(form.Action, form.With("name", "New name").Body));

        SiteLook now = Look;
        Assert.Equal("New name", now.Name);
        Decorate();
        SiteLook expected = Look;
        expected.Name = "New name";
        Assert.Equal(Json(expected), Json(now));
    }

    [Fact]
    public async Task AppearanceSavedAsItIsChangesNothing()
    {
        Decorate();
        string before = Json(Look);
        var form = new PageForm(await Owner.ReadAsync("/site"), "look-form");

        await SavedAsync(Owner.PostAsync(form.Action, form.Body));
        Assert.Equal(before, Json(Look));
    }

    // A time zone only the machine a backup came from has (a Linux id on Windows): listed and kept, but no other unknown one
    [Fact]
    public async Task ATimeZoneThisMachineDoesntHaveStays()
    {
        Decorate();
        app.Get<PanelStore>().Change(data => data.Site.TimeZone = "Example/Elsewhere");
        var form = new PageForm(await Owner.ReadAsync("/site"), "look-form");
        await SavedAsync(Owner.PostAsync(form.Action, form.With("footer", "Another footer").Body));
        Assert.Equal(("Another footer", "Example/Elsewhere"), (Look.Footer, Look.TimeZone));

        form = new PageForm(await Owner.ReadAsync("/site"), "look-form");
        await SavedAsync(Owner.PostAsync(form.Action, form.With("timeZone", "Example/Nowhere").Body));
        Assert.Equal("", Look.TimeZone);
    }

    // Its boxes: unticked is off, although a browser doesn't send an unticked box
    [Fact]
    public async Task AppearancesBoxesGoOnAndOff()
    {
        Decorate();
        foreach (bool on in new[] { true, false })
        {
            string[] boxes = ["motion", "serverMaps", "homeBanner", "homeTop", "homeNew", "homeModes", "homeCommands", "homeOffers", "homePlayer", "homeBoard", "homeMissions"];
            var form = new PageForm(await Owner.ReadAsync("/site"), "look-form");
            foreach (string box in boxes)
                form.With(box, null).With(box, null);   // As drawn: the box when it's ticked, and its hidden "false"
            await SavedAsync(Owner.PostAsync(form.Action, form.Body + string.Concat(boxes.Select(box => on ? $"&{box}=true&{box}=false" : $"&{box}=false"))));
            Assert.All([Look.Motion, Look.ServerMaps, Look.HomeBanner, Look.HomeTop, Look.HomeNew, Look.HomeModes, Look.HomeCommands, Look.HomeOffers, Look.HomePlayer, Look.HomeBoard, Look.HomeMissions], set => Assert.Equal(on, set));
        }
    }

    // Reset: the look is a new panel's, and everything else stays. A setting added since fails here until it's decided which it is
    [Fact]
    public async Task ResetPutsBackTheLookAndKeepsTheRest()
    {
        string[] look = ["Accent", "Warn", "Bars", "BarsLight", "BarsOpacity", "PageOpacity", "Surface", "Page", "Font", "LogoHeight", "Pattern", "PatternStrength", "Radius",
            "Background", "Banner", "HomePlayerBackground", "ServerMaps", "Motion", "Dim", "Theme"];
        string[] old = ["Solid", "Panel", "Notify"];   // Older settings: gone with the look, and no form has them
        Decorate();
        app.Get<PanelStore>().Change(data => (data.Site.Logo, data.Site.FooterLogo, data.Site.Favicon) = ("logo.png", "footer-logo.png", "favicon.png"));
        SiteLook before = Look, plain = new();
        var settings = typeof(SiteLook).GetProperties().Where(p => p.CanWrite).ToList();
        Assert.All(settings.Where(p => !old.Contains(p.Name)), p => Assert.NotEqual((p.Name, p.GetValue(plain)), (p.Name, p.GetValue(before))));

        var form = new PageForm(await Owner.ReadAsync("/site"), "look-form");
        await SavedAsync(Owner.PostAsync(form.Action, form.With("name", "Typed, then reset").Body + "&reset=true"));
        SiteLook now = Look;
        Assert.All(settings, p => Assert.Equal((p.Name, p.GetValue(look.Contains(p.Name) || old.Contains(p.Name) ? plain : before)), (p.Name, p.GetValue(now))));
        app.Get<PanelStore>().Change(data => data.Site = new SiteLook());
    }

    // A save that fails or is refused leaves the pictures the site has, and keeps none of the new ones
    [Fact]
    public async Task ThePicturesStayWhenTheyCantBeReplaced()
    {
        var store = app.Get<PanelStore>();
        string folder = app.Get<SiteTheme>().Folder;
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0];
        async Task<HttpResponseMessage> SendAsync(byte[] picture, string stamp = "")
        {
            using var form = new MultipartFormDataContent { { new StringContent(stamp), "stamp" } };
            foreach (string field in new[] { "logo", "footerLogo", "favicon", "bannerPicture" })
                form.Add(new ByteArrayContent(picture), field, "mine.png");
            return await Owner.PostAsync("/site?handler=Site", form);
        }
        string[] Named() => [Look.Logo, Look.FooterLogo, Look.Favicon, Look.HomeBannerPicture];
        string[] Kept() => Directory.GetFiles(folder).Select(file => Path.GetFileName(file)).Where(file => file.Contains("logo-") || file.StartsWith("favicon-") || file.StartsWith("home-banner-")).Order().ToArray();
        await SavedAsync(SendAsync(png));
        string[] had = Named();
        Assert.Equal(had.Order(), Kept());

        string copy = Path.Combine(store.DataDirectory, "panel.json.tmp");
        Directory.CreateDirectory(copy);   // Its new copy can't be written
        Assert.NotEqual(HttpStatusCode.Redirect, (await SendAsync([.. png, 1])).StatusCode);
        Assert.NotEqual(HttpStatusCode.Redirect, (await Owner.PostAsync("/site?handler=Site", "removeLogo=true&removeBannerPicture=true")).StatusCode);
        Directory.Delete(copy);
        Assert.NotEqual(HttpStatusCode.Redirect, (await SendAsync([.. png, 1], "0123456789ABCDEF")).StatusCode);   // Someone else saved
        Assert.Equal(had, Named());
        Assert.Equal(had.Order(), Kept());
        Assert.All(had, file => Assert.Equal(png, File.ReadAllBytes(Path.Combine(folder, file))));

        await SavedAsync(SendAsync([.. png, 1]));   // Saved: the new ones, and only those
        Assert.Empty(had.Intersect(Named()));
        Assert.Equal(Named().Order(), Kept());
        await SavedAsync(Owner.PostAsync("/site?handler=Site", "removeLogo=true&removeFooterLogo=true&removeFavicon=true&removeBannerPicture=true"));
        Assert.All(Named(), Assert.Empty);
        Assert.Empty(Kept());
    }

    // The banner on the Servers page: drawn, then the owner's picture (up to 2 MB), their SVG in the page itself, then drawn again
    [Fact]
    public async Task TheBannerTakesAPictureAndGivesItBack()
    {
        Decorate();
        app.Get<PanelStore>().Change(data => { data.Site.HomeBanner = true; data.Site.HomeBannerPicture = ""; });
        string drawn = await app.As(null).ReadAsync("/");
        Assert.Contains("<p lang=\"\" class=\"hb-tagline\">Since 2020<", drawn);   // In no language, so a Turkish reader sees no İ in its capitals
        Assert.Contains("class=\"hb-name\">Example<span class=\"logo-io\">.gg</span></span>", drawn);   // With no space between the two

        async Task<HttpResponseMessage> SendAsync(byte[]? picture, bool remove = false)
        {
            var form = new MultipartFormDataContent { { new StringContent("true"), "homeBanner" } };
            if (picture != null) form.Add(new ByteArrayContent(picture), "bannerPicture", "mine.png");
            if (remove) form.Add(new StringContent("true"), "removeBannerPicture");
            return await Owner.PostAsync("/site?handler=Site", form);
        }
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0];
        Assert.NotEqual(HttpStatusCode.Redirect, (await SendAsync("Just words"u8.ToArray())).StatusCode);
        Assert.NotEqual(HttpStatusCode.Redirect, (await SendAsync([.. png, .. new byte[2 * 1024 * 1024]])).StatusCode);
        Assert.Equal("", Look.HomeBannerPicture);

        await SavedAsync(SendAsync(png));
        string picture = Look.HomeBannerPicture;
        Assert.Matches("^home-banner-[0-9a-f]{6}[.]png$", picture);
        Assert.Equal("Since 2020", Look.Tagline);
        string page = await app.As(null).ReadAsync("/");
        Assert.Contains($"class=\"home-banner own\"><img src=\"/branding/{picture}?v=", page);
        Assert.DoesNotContain("hb-tagline", page);
        Assert.Equal(png, await (await app.As(null).GetAsync("/branding/" + picture)).Content.ReadAsByteArrayAsync());

        await SavedAsync(SendAsync("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1920 240\"><script>alert(1)</script><path class=\"accent\" d=\"M0 0H9V9Z\"/></svg>"u8.ToArray()));
        string drawing = Look.HomeBannerPicture;
        Assert.EndsWith(".svg", drawing);
        page = await app.As(null).ReadAsync("/");
        Assert.Contains("class=\"home-banner own\"><svg preserveAspectRatio=\"xMidYMid slice\"", page);
        Assert.Contains("<path class=\"accent\" d=\"M0 0H9V9Z\"", page);
        Assert.DoesNotContain("alert(1)", page);
        Assert.False(File.Exists(Path.Combine(app.Get<SiteTheme>().Folder, picture)));

        await SavedAsync(SendAsync(null, remove: true));
        Assert.Equal("", Look.HomeBannerPicture);
        Assert.False(File.Exists(Path.Combine(app.Get<SiteTheme>().Folder, drawing)));
        Assert.Contains("class=\"hb-tagline\"", await app.As(null).ReadAsync("/"));
    }

    // The player of the week: off as the panel comes, then a band with the owner's picture behind it and the only Discord button
    [Fact]
    public async Task TheServersPageShowsThePlayerOfTheWeek()
    {
        Decorate();
        app.Get<PanelStore>().Change(data =>
        {
            var plain = new SiteLook();
            (data.Site.HomeBanner, data.Site.HomePlayer, data.Site.HomeBoard, data.Site.HomeMissions, data.Site.HomeModes, data.Site.HomeCommands, data.Site.HomeOffers) =
                (plain.HomeBanner, plain.HomePlayer, plain.HomeBoard, plain.HomeMissions, plain.HomeModes, plain.HomeCommands, plain.HomeOffers);
            data.Links = [new() { Label = "Discord", Url = "https://discord.gg/example", Icon = "discord" }];
        });
        string page = await app.As(null).ReadAsync("/");
        Assert.DoesNotContain("home-banner", page);
        Assert.DoesNotContain("home-band", page);
        Assert.DoesNotContain("home-modes", page);
        Assert.DoesNotContain("home-commands", page);
        Assert.DoesNotContain("home-offers", page);

        app.Get<PanelStore>().Change(data => data.Site.HomePlayer = true);
        page = await app.As(null).ReadAsync("/");
        Assert.Matches("class=\"home-band pic *\"", page);
        Assert.DoesNotContain("band-arrow", page);   // One slide: nothing to turn
        Assert.Contains("<img class=\"home-band-drift\" src=\"/media/harbour.png\"", page);
        Assert.Contains("class=\"button primary\" href=\"https://discord.gg/example\"", page);
        Assert.DoesNotContain("home-card discord", page);   // Its line at the end would say it twice

        app.Get<PanelStore>().Change(data => data.Site.HomePlayerBackground = "own:gone.png");   // Deleted since: the site's own background
        Assert.Contains("<img class=\"home-band-drift\" src=\"/media/harbour.png\"", await app.As(null).ReadAsync("/"));
        app.Get<PanelStore>().Change(data => data.Site.HomePlayerBackground = "room:smoke");
        Assert.Contains("home-band-back room-smoke", await app.As(null).ReadAsync("/"));
        app.Get<PanelStore>().Change(data => { data.Site = new SiteLook(); data.Links = []; });
    }

    // The Servers page's chat commands: the owner's groups, each with its line, commands and words, with Markdown but never as HTML
    [Fact]
    public async Task TheServersPageShowsTheOwnersCommands()
    {
        app.Get<PanelStore>().Change(data => data.Site = new SiteLook());
        var form = new PageForm(await Owner.ReadAsync("/site"), "look-form");
        const string text = "!game Menu\r\n## Surf, Bhop | Timers and records\r\n!r | Back to the start\r\n- `!top 10` Best <b>times</b>\r\nTimes are **saved**, see [rules](/rules) or [this](javascript:alert)";
        await SavedAsync(Owner.PostAsync(form.Action, form.With("homeCommandsText", text).Body + "&homeCommands=true"));

        var groups = CommandGroup.Read(Look.HomeCommandsText);
        Assert.Equal(("", ("!game", "Menu")), (groups[0].Title, Assert.Single(groups[0].Lines)));
        Assert.Equal(("Surf, Bhop", "Timers and records"), (groups[1].Title, groups[1].About));
        Assert.Equal([("!r", "Back to the start"), ("!top 10", "Best <b>times</b>"), ("", "Times are **saved**, see [rules](/rules) or [this](javascript:alert)")], groups[1].Lines);
        string page = await (await app.As(null).GetAsync("/")).Content.ReadAsStringAsync();   // As sent, not decoded
        Assert.Matches("<kbd>!r</kbd> *<span>Back to the start</span>", page);
        Assert.Contains("Best &lt;b&gt;times&lt;/b&gt;", page);
        Assert.Contains("Times are <strong>saved</strong>, see <a href=\"/rules\">rules</a> or [this](javascript:alert)", page);   // Markdown, as in the rules

        form = new PageForm(await Owner.ReadAsync("/site"), "look-form");
        Assert.NotEqual(HttpStatusCode.Redirect, (await Owner.PostAsync(form.Action, form.With("homeCommandsText", new string('x', CommandGroup.MaxText + 1)).Body)).StatusCode);
        app.Get<PanelStore>().Change(data => data.Site.HomeCommandsText = "");   // On, with nothing to show
        Assert.DoesNotContain("home-commands", await app.As(null).ReadAsync("/"));
        app.Get<PanelStore>().Change(data => data.Site = new SiteLook());
    }

    // A page of the owner's own: added by the same form as the panel's pages, at its own address and in the header, then gone
    [Fact]
    public async Task TheOwnerAddsAPageOfTheirOwn()
    {
        const string text = "Made <i>here</i>.\r\n## [star] First | In a few words\r\nIt does **this**.\r\n- One\r\n- Two\r\n[Download](https://example.gg/get) [Rules](/rules)\r\n## Second\r\nNo [link](https://example.gg) alone";
        var form = new PageForm(await Owner.ReadAsync("/site"), "id=\"page-form-new\"");
        Assert.NotEqual(HttpStatusCode.Redirect, (await Owner.PostAsync(form.Action, form.With("text", text).Body)).StatusCode);   // No name
        await SavedAsync(Owner.PostAsync(form.Action, form.With("label", "Our plugins").With("text", text).Body));

        OwnPage mine = Assert.Single(app.Get<PanelStore>().Current.OwnPages);
        var visitor = app.As(null);
        HttpResponseMessage answer = await visitor.GetAsync("/our-plugins");
        string page = await answer.Content.ReadAsStringAsync();   // As sent, not decoded
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains("Made &lt;i&gt;here&lt;/i&gt;.", page);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, "class=\"own-card\"").Count);
        Assert.Contains("<strong>this</strong>", page);
        Assert.Matches("<li>One</li> *<li>Two</li>", page);
        Assert.Matches("class=\"button primary\" href=\"https://example.gg/get\" target=\"_blank\" rel=\"noopener noreferrer\">Download<", page);
        Assert.Matches("class=\"button *\" href=\"/rules\">Rules<", page);
        Assert.Contains("href=\"/our-plugins\"", await visitor.ReadAsync("/bans"));   // In the header of every page
        Assert.Equal("/our-plugins", (await visitor.GetAsync("/pages/" + mine.Id)).Headers.Location?.ToString());

        // Emptied it's hidden, deleted it's gone with its name and address
        form = new PageForm(await Owner.ReadAsync("/site"), $"id=\"page-form-{mine.Id}\"");
        await SavedAsync(Owner.PostAsync(form.Action, form.With("text", "").Body));
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync("/our-plugins")).StatusCode);
        Assert.DoesNotContain("href=\"/our-plugins\"", await visitor.ReadAsync("/bans"));
        form = new PageForm(await Owner.ReadAsync("/site"), "handler=DeletePage", mine.Id);
        await SavedAsync(Owner.PostAsync(form.Action, form.Body));
        Assert.Empty(app.Get<PanelStore>().Current.OwnPages);
        Assert.DoesNotContain(mine.Id, app.Get<PanelStore>().Current.Pages.Keys);
    }

    // A banner on any page: the site's, or one of its own that's only kept while the page shows it
    [Fact]
    public async Task AppealIsNamedAndTakenOutOfTheFooterUnderPages()
    {
        var visitor = app.As(null);
        Assert.Contains("href=\"/profile?tab=tickets\">Appeal<", await visitor.ReadAsync("/privacy"));
        async Task SaveItAsync(string label, bool footer)
        {
            var form = new PageForm(await Owner.ReadAsync("/site"), "id=\"page-form-appeal\"");
            await SavedAsync(Owner.PostAsync(form.Action, form.With("label", label).With("footer", footer ? "true" : "false").Body));
        }
        await SaveItAsync("Unban me", true);
        Assert.Contains("href=\"/profile?tab=tickets\">Unban me<", await visitor.ReadAsync("/privacy"));
        await SaveItAsync("", false);
        Assert.DoesNotContain("href=\"/profile?tab=tickets\"", await visitor.ReadAsync("/privacy"));
        await SaveItAsync("", true);
        Assert.False(app.Get<PanelStore>().Current.Pages.ContainsKey("appeal"));   // All as built in: nothing kept
    }

    [Fact]
    public async Task APageTakesABanner()
    {
        var store = app.Get<PanelStore>();
        store.Change(data => { data.Rules = "Be nice"; data.Site = new SiteLook { Tagline = "Since 2020" }; });
        var visitor = app.As(null);
        Assert.DoesNotContain("home-banner", await visitor.ReadAsync("/rules"));

        var form = new PageForm(await Owner.ReadAsync("/site"), "id=\"page-form-rules\"");
        await SavedAsync(Owner.PostAsync(form.Action, form.With("banner", "site").Body));
        Assert.Contains("class=\"hb-tagline\">Since 2020<", await visitor.ReadAsync("/rules"));
        Assert.DoesNotContain("home-banner", await visitor.ReadAsync("/bans"));

        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0];
        using var upload = new MultipartFormDataContent
        {
            { new StringContent("rules"), "id" }, { new StringContent("Be nice"), "text" }, { new StringContent("site"), "banner" }, { new ByteArrayContent(png), "bannerFile", "mine.png" }
        };
        await SavedAsync(Owner.PostAsync("/site?handler=Page", upload));
        string picture = store.Current.Pages["rules"].BannerPicture;
        Assert.Contains($"class=\"home-banner own\"><img src=\"/branding/{picture}?v=", await visitor.ReadAsync("/rules"));
        Assert.Equal(png, await (await visitor.GetAsync("/branding/" + picture)).Content.ReadAsByteArrayAsync());

        // Refused for its address: the picture it has stays, and the new one isn't kept
        using var refused = new MultipartFormDataContent
        {
            { new StringContent("rules"), "id" }, { new StringContent("Be nice"), "text" }, { new StringContent("not an address"), "slug" }, { new ByteArrayContent([.. png, 1]), "bannerFile", "other.png" }
        };
        Assert.NotEqual(HttpStatusCode.Redirect, (await Owner.PostAsync("/site?handler=Page", refused)).StatusCode);
        Assert.Equal(picture, Path.GetFileName(Assert.Single(Directory.GetFiles(app.Get<SiteTheme>().Folder, "page-rules*"))));
        Assert.Equal(png, await (await visitor.GetAsync("/branding/" + picture)).Content.ReadAsByteArrayAsync());

        form = new PageForm(await Owner.ReadAsync("/site"), "id=\"page-form-rules\"");   // Saved as it is: the picture stays
        await SavedAsync(Owner.PostAsync(form.Action, form.Body));
        Assert.Equal(("picture", picture), (store.Current.Pages["rules"].Banner, store.Current.Pages["rules"].BannerPicture));
        await SavedAsync(Owner.PostAsync(form.Action, form.With("banner", "none").Body));
        Assert.DoesNotContain("home-banner", await visitor.ReadAsync("/rules"));
        Assert.False(File.Exists(Path.Combine(app.Get<SiteTheme>().Folder, picture)));

        // A text page can be a panel over the site's background, with or without a banner. Other pages have no box for it
        Assert.Contains("data-scenery=\"\"", await visitor.ReadAsync("/rules"));
        await SavedAsync(Owner.PostAsync(form.Action, form.With("background", "true").Body));
        Assert.Contains("data-scenery=\"pick\"", await visitor.ReadAsync("/rules"));
        Assert.Contains("name=\"background\" value=\"true\" checked", Dialog(await Owner.ReadAsync("/site"), "rules"));
        Assert.DoesNotContain("name=\"background\"", Dialog(await Owner.ReadAsync("/site"), "vip"));
        await SavedAsync(Owner.PostAsync("/site?handler=Page", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = "vip", ["header"] = "true", ["background"] = "true" })));
        Assert.False(store.Current.Pages.ContainsKey("vip"));
        store.Change(data => { data.Rules = ""; data.Site = new SiteLook(); data.Pages.Remove("rules"); });

        static string Dialog(string site, string page) => System.Text.RegularExpressions.Regex.Match(site, $"id=\"page-form-{page}\".*?</form>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
    }

    // A new card picture replaces the map's old one and its small copy, not its banner: players have that on their profiles
    [Fact]
    public async Task AMapPictureLeavesTheMapsBanner()
    {
        string folder = app.Get<MapPictures>().Folder;
        foreach (string file in new[] { "de_example.jpg", "de_example.thumb.webp", "de_example.wide.jpg" })
            File.WriteAllBytes(Path.Combine(folder, file), [0xFF, 0xD8, 0xFF, 0]);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("map"), "kind" }, { new StringContent("de_example"), "map" },
            { new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]), "file", "mine.png" }
        };

        await SavedAsync(Owner.PostAsync("/site?handler=Upload", form));

        Assert.Equal(["de_example.png", "de_example.wide.jpg"], Directory.GetFiles(folder, "de_example.*").Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // A new background replaces the one of its name, of whatever type, and leaves those whose names only start the same
    [Fact]
    public async Task ABackgroundLeavesTheOthers()
    {
        string folder = app.Get<Backgrounds>().Folder;
        foreach (string file in new[] { "example.jpg", "example.night.png", "example.day.webm" })
            File.WriteAllBytes(Path.Combine(folder, file), [0xFF, 0xD8, 0xFF, 0]);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("background"), "kind" }, { new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]), "file", "example.png" }
        };

        await SavedAsync(Owner.PostAsync("/site?handler=Upload", form));

        Assert.Equal(["example.day.webm", "example.night.png", "example.png"], Directory.GetFiles(folder, "example.*").Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // The panel answers 400 to a name AllowedHosts leaves out, GameModeManager's too, so the page says so
    [Theory]
    [InlineData("wss://agent.example.gg/agent", "panel.example.gg;agent.example.gg", null)]
    [InlineData("wss://AGENT.example.gg:8443/agent", " agent.example.gg ", null)]
    [InlineData("wss://agent.example.gg/agent", "*.example.gg", null)]
    [InlineData("wss://agent.example.gg/agent", "*", null)]
    [InlineData("wss://agent.example.gg/agent", "", null)]
    [InlineData("wss://agent.example.gg/agent", null, null)]
    [InlineData("wss://agent.example.gg/agent", "panel.example.gg;", "agent.example.gg")]
    [InlineData("wss://example.gg/agent", "*.example.gg", "example.gg")]
    public void AnAddressThePanelRefusesIsNamed(string address, string? allowed, string? refused) => Assert.Equal(refused, GmmSettings.RefusedHost(address, allowed));

    // Setup's background upload has no name field: the name a background of that file already has stays
    [Fact]
    public async Task AnUploadWithoutANameKeepsTheOneItHas()
    {
        Decorate();
        app.Get<PanelStore>().Change(data => data.BackgroundNames["harbour.png"] = "Harbour at night");
        async Task Upload(string? title)
        {
            using var form = new MultipartFormDataContent { { new StringContent("background"), "kind" } };
            if (title != null)
                form.Add(new StringContent(title), "title");
            form.Add(new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]), "file", "harbour.png");
            await SavedAsync(Owner.PostAsync("/site?handler=Upload", form));
        }

        await Upload(null);
        Assert.Equal("Harbour at night", app.Get<PanelStore>().Current.BackgroundNames["harbour.png"]);
        await Upload("");   // Site settings' own form, its name left empty
        Assert.DoesNotContain("harbour.png", app.Get<PanelStore>().Current.BackgroundNames.Keys);
    }
}
