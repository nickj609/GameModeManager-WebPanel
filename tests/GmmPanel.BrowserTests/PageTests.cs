using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

[Collection(PanelCollection.Name)]
public class PageTests(PanelHost panel)
{
    // Each main page opens as itself (no redirect to sign-in, Denied or Error) with nothing in the console
    [Theory]
    [InlineData("Home", "/", PanelHost.Owner)]
    [InlineData("Manage", "/servers/Production", PanelHost.Owner)]
    [InlineData("Moderate", "/moderate", PanelHost.Owner)]
    [InlineData("Missions", "/missions", PanelHost.Owner)]
    [InlineData("Stats", "/stats", PanelHost.Owner)]
    [InlineData("Public profile", "/u/" + PanelHost.Player, null)]
    [InlineData("Server page", "/server/Production", null)]
    [InlineData("Bans", "/bans", null)]
    [InlineData("VIP", "/vip", null)]
    [InlineData("Game modes", "/modes", null)]
    [InlineData("Own page", "/pages/own-guide", null)]
    [InlineData("Store", "/store", PanelHost.Player)]
    [InlineData("Report", "/report", PanelHost.Player)]
    [InlineData("Site settings", "/site", PanelHost.Owner)]
    public async Task Page_loads_without_errors(string name, string path, string? signedInAs)
    {
        IPage page = await panel.OpenAsync(signedInAs);
        var watch = new PageWatch(page, panel.BaseUrl);

        IResponse? response = await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });

        Assert.Equal(200, response?.Status);
        Assert.Equal(panel.BaseUrl + path, page.Url.Split('#')[0]);
        await Expect(page.Locator("main h1, main h2").First).ToBeVisibleAsync();
        await watch.AssertCleanAsync(name);
        await page.Context.CloseAsync();
    }

    // Manage's buttons post through htmx: the answer lands in the toasts, and the server's next status (FakeAgent applies
    // the command) turns Start warmup into End warmup. On Test, so the other tests see Production as it started.
    [Fact]
    public async Task Manage_starts_warmup_through_htmx()
    {
        IPage page = await panel.OpenAsync();
        var watch = new PageWatch(page, panel.BaseUrl);
        await page.GotoAsync("/servers/Test", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator overview = page.Locator("#server-body .pane[data-pane=overview]");

        await overview.GetByRole(AriaRole.Button, new() { Name = "Start warmup", Exact = true }).ClickAsync();

        await Expect(page.Locator("#toasts .toast.ok")).ToBeVisibleAsync();
        await Expect(page.Locator("#toasts .toast.err")).ToHaveCountAsync(0);
        await Expect(page.Locator("#server-body .pane[data-pane=overview]").GetByRole(AriaRole.Button, new() { Name = "End warmup", Exact = true }))
            .ToBeVisibleAsync(new() { Timeout = 15_000 });
        await watch.AssertCleanAsync("Manage warmup");
        await page.Context.CloseAsync();
    }
}
