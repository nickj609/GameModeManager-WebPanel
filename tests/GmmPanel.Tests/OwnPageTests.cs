using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GmmPanel.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace GmmPanel.Tests;

// The owner's own pages (Site settings, Pages) among the panel's: which addresses they may have, who finds them, and what's
// left once one is deleted
[Collection(AloneCollection.Name)]
public sealed class OwnPageTests(PanelApp app) : IClassFixture<PanelApp>, IDisposable
{
    private PanelApp.Person Owner => app.As(PanelApp.Owner);
    private PanelStore Store => app.Get<PanelStore>();

    public void Dispose() => Store.Change(data =>
    {
        data.OwnPages.Clear();
        data.Pages.Clear();
        data.MenuLinks.Clear();
        data.Integrations.Remove("feature:search");
        data.PublicUrl = "";
    });

    private void Add(string id, PageName name, string text = "How to join us") => Store.Change(data =>
    {
        data.OwnPages.Add(new OwnPage { Id = id, Text = text });
        data.Pages[id] = name;
    });

    private async Task<string> SaveAsync(string label, string slug)
    {
        var form = new PageForm(await Owner.ReadAsync("/site"), "id=\"page-form-new\"");
        HttpResponseMessage answer = await Owner.PostAsync(form.Action, form.With("label", label).With("slug", slug).With("text", "How to join us").Body);
        return answer.StatusCode == HttpStatusCode.Redirect ? "" : WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync());
    }

    // Accent buttons: on until the owner unticks it, for one card or many
    [Fact]
    public async Task TheFirstButtonOfEachCardTakesTheAccentWhenTheOwnerSaysSo()
    {
        const string one = "## Donate | Thanks\n[Give](https://example.gg/give) [More](/rules)", two = one + "\n## Shop\n[Buy](https://example.gg/buy)";
        async Task<int> AccentsAsync() => Regex.Count(await app.As(null).ReadAsync("/one"), "class=\"button primary\" href=\"https://example.gg/(give|buy)\"");
        async Task SaveItAsync(string text, string? ticked)
        {
            var form = new PageForm(await Owner.ReadAsync("/site"), "id=\"page-form-own-one\"");
            Assert.Equal(HttpStatusCode.Redirect, (await Owner.PostAsync(form.Action, form.With("text", text).With("accentButtons", ticked ?? "false").Body)).StatusCode);
        }
        Add("own-one", new PageName { Label = "One", Slug = "one" }, one);
        Assert.Equal(1, await AccentsAsync());
        await SaveItAsync(one, null);
        Assert.Equal(0, await AccentsAsync());
        await SaveItAsync(two, "true");
        Assert.Equal(2, await AccentsAsync());
        await SaveItAsync(two, null);
        Assert.Equal(0, await AccentsAsync());
    }

    // Every address the panel answers: what it maps, each folder and file in wwwroot, and where a sign-in comes back to
    [Fact]
    public async Task NoPageTakesAnAddressOfThePanels()
    {
        var mapped = app.Get<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(route => (route.RoutePattern.PathSegments.FirstOrDefault()?.Parts[0] as RoutePatternLiteralPart)?.Content).OfType<string>();
        string wwwroot = Path.Combine(PublicFeaturesTests.Repo(), "src", "GmmPanel", "wwwroot");
        string[] addresses = [.. mapped, .. Directory.GetFileSystemEntries(wwwroot).Select(entry => Path.GetFileName(entry)), "signin-steam"];
        Assert.Contains("stats", addresses);
        Assert.Contains("healthz", addresses);
        Assert.Contains("skins3d", addresses);
        Assert.All(addresses, address => Assert.True(SitePages.Taken(Store.Current, "own-new", address.ToLowerInvariant()), address));

        // Steam is the only sign-in that comes back to an address. Another one's goes in Program.cs too, beside Steam's
        var schemes = await app.Get<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        Assert.Equal("Steam", Assert.Single(schemes, scheme => typeof(IAuthenticationRequestHandler).IsAssignableFrom(scheme.HandlerType)).Name);

        foreach (string address in new[] { "signin-steam", "skins3d", "Stats" })
            Assert.Contains($"/{address.ToLowerInvariant()} is already a page here.", await SaveAsync("Join", address));
        Assert.Empty(Store.Current.OwnPages);
        Assert.Equal("", await SaveAsync("Signin steam", ""));   // From its name: it stays at its built-in address
        OwnPage page = Assert.Single(Store.Current.OwnPages);
        Assert.Equal("/pages/" + page.Id, SitePages.Href(Store.Current, page.Id));
    }

    // One that has such an address already (panel.json by hand, an older panel's) doesn't answer there
    [Fact]
    public async Task APageAtAnAddressOfThePanelsBlocksNothing()
    {
        Add("own-one", new PageName { Label = "Join", Slug = "signin-steam" });
        Add("own-two", new PageName { Label = "Models", Slug = "skins3d" });
        var visitor = app.As(null);
        Assert.DoesNotContain("How to join us", await visitor.ReadAsync("/signin-steam"));
        string model = Directory.GetFiles(Path.Combine(PublicFeaturesTests.Repo(), "src", "GmmPanel", "wwwroot", "skins3d"), "*", SearchOption.AllDirectories)[0];
        string file = model[(model.IndexOf("skins3d", StringComparison.Ordinal) + "skins3d".Length)..].Replace('\\', '/');
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/skins3d" + file)).StatusCode);

        foreach (string id in new[] { "own-one", "own-two" })
        {
            Assert.Contains("How to join us", await visitor.ReadAsync("/pages/" + id));
            Assert.Contains($"href=\"/pages/{id}\"", await visitor.ReadAsync("/bans"));   // Its link in the header
        }
    }

    // In neither the header nor the footer: only for those given its address
    [Fact]
    public async Task APageLinkedNowhereIsntListed()
    {
        Store.Change(data => { data.Integrations["feature:search"] = true; data.PublicUrl = "https://panel.example.gg"; });
        Add("own-one", new PageName { Label = "Joining", Slug = "joining", Header = false, Footer = false });
        var visitor = app.As(null);
        foreach (bool footer in new[] { false, true })
        {
            Store.Change(data => data.Pages["own-one"].Footer = footer);
            HttpResponseMessage page = await visitor.GetAsync("/joining");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            string html = await page.Content.ReadAsStringAsync();
            Assert.Contains("How to join us", html);
            Assert.Contains($"<meta name=\"robots\" content=\"{(footer ? "index, follow" : "noindex, nofollow")}\">", html);
            Assert.Equal(footer, (await visitor.ReadAsync("/sitemap.xml")).Contains("https://panel.example.gg/joining"));
            Assert.Equal(footer, (await visitor.ReadAsync("/search?q=joining")).Contains("href=\"/joining\""));
        }
    }

    [Fact]
    public async Task ADeletedPageTakesItsMenuLinksAlong()
    {
        Add("own-one", new PageName { Label = "Join", Slug = "join" });
        Add("own-two", new PageName { Label = "Team" });
        Store.Change(data => data.MenuLinks = [.. new[] { "/join", "/pages/own-one", "/join#first", "/pages/own-two", "/rules", "https://example.gg/join" }.Select(url => new MenuLink { Label = url, Url = url })]);

        var form = new PageForm(await Owner.ReadAsync("/site"), "handler=DeletePage", "own-one");
        Assert.Equal(HttpStatusCode.Redirect, (await Owner.PostAsync(form.Action, form.Body)).StatusCode);
        Assert.Equal("own-two", Assert.Single(Store.Current.OwnPages).Id);
        Assert.Equal(["/pages/own-two", "/rules", "https://example.gg/join"], Store.Current.MenuLinks.Select(link => link.Url));
    }

    // A page's new address: nothing answers at the old one, so the menu's links to it change with it
    [Fact]
    public async Task AMovedPageTakesItsMenuLinksAlong()
    {
        Add("own-one", new PageName { Label = "Join", Slug = "join" });
        Store.Change(data => data.MenuLinks = [.. new[] { "/join", "/join#first", "/joining", "/rules", "https://example.gg/join" }.Select(url => new MenuLink { Label = url, Url = url })]);

        var form = new PageForm(await Owner.ReadAsync("/site"), "id=\"page-form-own-one\"");
        Assert.Equal(HttpStatusCode.Redirect, (await Owner.PostAsync(form.Action, form.With("slug", "apply").Body)).StatusCode);
        Assert.Equal(["/apply", "/apply#first", "/joining", "/rules", "https://example.gg/join"], Store.Current.MenuLinks.Select(link => link.Url));
    }

    // Pages typed into panel.json by hand: every page of the panel draws the links to them, so a wrong id broke them all
    [Fact]
    public async Task AWrongIdInPanelJsonBreaksNoPage()
    {
        string path = Path.Combine(Store.DataDirectory, "panel.json");
        JsonNode panel = JsonNode.Parse(File.ReadAllText(path))!;
        panel["ownPages"] = new JsonArray(new[] { "own-good", "", "Our plugins", "own-good", "rules", "own-a/b", "own-" }.Select(id => (JsonNode)new JsonObject { ["id"] = id, ["text"] = $"The text of ({id})" }).ToArray());
        panel["pages"] = new JsonObject { ["Our plugins"] = new JsonObject { ["label"] = "Plugins", ["slug"] = "plugins" }, ["rules"] = new JsonObject { ["label"] = "House rules" } };
        File.WriteAllText(path, panel.ToJsonString());

        string[] ids = [.. new PanelStore(Store.DataDirectory).Current.OwnPages.Select(page => page.Id)];
        Assert.Equal(["own-good", "own-page", "own-our-plugins", "own-good-2", "own-rules", "own-a-b", "own-page-2"], ids);
        Assert.Equal(ids, new PanelStore(Store.DataDirectory).Current.OwnPages.Select(page => page.Id));   // The same each time

        Store.Change(_ => { });   // Reads the file as it is now
        var visitor = app.As(null);
        foreach (string page in new[] { "/", "/bans", "/privacy" })
            Assert.Equal((page, HttpStatusCode.OK), (page, (await visitor.GetAsync(page)).StatusCode));
        Assert.Equal(HttpStatusCode.OK, (await Owner.GetAsync("/site")).StatusCode);
        Assert.Contains("The text of (Our plugins)", await visitor.ReadAsync("/plugins"));
        Assert.Contains("The text of (own-a/b)", await visitor.ReadAsync("/pages/own-a-b"));
        Assert.Equal("House rules", Store.Current.Pages["rules"].Label);
    }
}
