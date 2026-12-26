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
            Name = "Example.gg", Sub = "Community servers", Footer = "Example.gg since 2020", HomeBanner = true, HomeBannerPicture = "home-banner.png", Tagline = "Since 2020", HomePlayer = true, HomePlayerBackground = "own:harbour.png", Accent = "#c0392b", Warn = "#e0a030", Bars = "#101014",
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

    // Its four boxes: unticked is off, although a browser doesn't send an unticked box
    [Fact]
    public async Task AppearancesBoxesGoOnAndOff()
    {
        Decorate();
        foreach (bool on in new[] { true, false })
        {
            var form = new PageForm(await Owner.ReadAsync("/site"), "look-form");
            form.With("motion", null).With("serverMaps", null);   // As drawn: the box when it's ticked, or its hidden "false"
            form.With("motion", null).With("serverMaps", null);
            foreach (string box in new[] { "homeBanner", "homeBanner", "homePlayer", "homePlayer" })
                form.With(box, null);
            string boxes = on ? "&motion=true&motion=false&serverMaps=true&serverMaps=false&homeBanner=true&homeBanner=false&homePlayer=true&homePlayer=false" : "&motion=false&serverMaps=false&homeBanner=false&homePlayer=false";
            await SavedAsync(Owner.PostAsync(form.Action, form.Body + boxes));
            Assert.Equal((on, on, on, on), (Look.Motion, Look.ServerMaps, Look.HomeBanner, Look.HomePlayer));
        }
    }

    // The banner on the Servers page: drawn, then the owner's picture (up to 2 MB), their SVG in the page itself, then drawn again
    [Fact]
    public async Task TheBannerTakesAPictureAndGivesItBack()
    {
        Decorate();
        app.Get<PanelStore>().Change(data => { data.Site.HomeBanner = true; data.Site.HomeBannerPicture = ""; });
        Assert.Contains("class=\"hb-tagline\">Since 2020<", await app.As(null).ReadAsync("/"));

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
        Assert.Equal(("home-banner.png", "Since 2020"), (Look.HomeBannerPicture, Look.Tagline));
        string page = await app.As(null).ReadAsync("/");
        Assert.Contains("class=\"home-banner own\"><img src=\"/branding/home-banner.png?v=", page);
        Assert.DoesNotContain("hb-tagline", page);
        Assert.Equal(png, await (await app.As(null).GetAsync("/branding/home-banner.png")).Content.ReadAsByteArrayAsync());

        await SavedAsync(SendAsync("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1920 240\"><script>alert(1)</script><path class=\"accent\" d=\"M0 0H9V9Z\"/></svg>"u8.ToArray()));
        Assert.Equal("home-banner.svg", Look.HomeBannerPicture);
        page = await app.As(null).ReadAsync("/");
        Assert.Contains("class=\"home-banner own\"><svg preserveAspectRatio=\"xMidYMid slice\"", page);
        Assert.Contains("<path class=\"accent\" d=\"M0 0H9V9Z\"", page);
        Assert.DoesNotContain("alert(1)", page);
        Assert.False(File.Exists(Path.Combine(app.Get<SiteTheme>().Folder, "home-banner.png")));

        await SavedAsync(SendAsync(null, remove: true));
        Assert.Equal("", Look.HomeBannerPicture);
        Assert.False(File.Exists(Path.Combine(app.Get<SiteTheme>().Folder, "home-banner.svg")));
        Assert.Contains("class=\"hb-tagline\"", await app.As(null).ReadAsync("/"));
    }

    // The player of the week: off as the panel comes, then a band with the owner's picture behind it and the only Discord button
    [Fact]
    public async Task TheServersPageShowsThePlayerOfTheWeek()
    {
        Decorate();
        app.Get<PanelStore>().Change(data =>
        {
            (data.Site.HomeBanner, data.Site.HomePlayer) = (new SiteLook().HomeBanner, new SiteLook().HomePlayer);
            data.Links = [new() { Label = "Discord", Url = "https://discord.gg/example", Icon = "discord" }];
        });
        string page = await app.As(null).ReadAsync("/");
        Assert.DoesNotContain("home-banner", page);
        Assert.DoesNotContain("home-band", page);

        app.Get<PanelStore>().Change(data => data.Site.HomePlayer = true);
        page = await app.As(null).ReadAsync("/");
        Assert.Contains("class=\"home-band pic\"", page);
        Assert.Contains("<img class=\"home-band-drift\" src=\"/media/harbour.png\"", page);
        Assert.Contains("class=\"button primary\" href=\"https://discord.gg/example\"", page);
        Assert.DoesNotContain("home-card discord", page);   // Its line at the end would say it twice

        app.Get<PanelStore>().Change(data => data.Site.HomePlayerBackground = "own:gone.png");   // Deleted since: the site's own background
        Assert.Contains("<img class=\"home-band-drift\" src=\"/media/harbour.png\"", await app.As(null).ReadAsync("/"));
        app.Get<PanelStore>().Change(data => data.Site.HomePlayerBackground = "room:smoke");
        Assert.Contains("home-band-back room-smoke", await app.As(null).ReadAsync("/"));
        app.Get<PanelStore>().Change(data => { data.Site = new SiteLook(); data.Links = []; });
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
