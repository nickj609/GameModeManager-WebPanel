using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// My profile: a link to one of its sections shows that section, on a phone too, and without JavaScript they're all there
[Collection(PanelCollection.Name)]
public class ProfileTests(PanelHost panel)
{
    private static readonly ViewportSize Phone = new() { Width = 390, Height = 664 };

    // How far the section's title is under the header, and where the keyboard is
    private const string Where = "() => Math.round(document.querySelector('.rail-pick').getBoundingClientRect().top - document.querySelector('.site-top').getBoundingClientRect().bottom)";

    // The footer's Appeal, for a player with a ban: the title, the box and its button are on the screen, and Tab goes to the box
    [Fact]
    public async Task Appeal_opens_on_the_appeal_on_a_phone()
    {
        IPage page = await panel.OpenAsync(PanelHost.Player, size: Phone);
        await page.GotoAsync("/profile?tab=tickets", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(page.Locator(".pane[data-pane=tickets]")).ToBeFocusedAsync();
        Assert.True(await page.EvaluateAsync<int>(Where) >= 0);
        await Expect(page.Locator(".rail-pick")).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(page.Locator("#appeal-text")).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(page.Locator("#appeal-form button[type=submit]")).ToBeInViewportAsync(new() { Ratio = 1 });
        Assert.Equal("none", await page.EvaluateAsync<string>("() => getComputedStyle(document.activeElement).outlineStyle"));
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.Locator("#appeal-text")).ToBeFocusedAsync();

        // Refused: what was wrong comes first, at the top
        await page.Locator("#appeal-text").FillAsync("short");
        await page.EvaluateAsync("() => document.getElementById('appeal-form').noValidate = true");
        await page.Locator("#appeal-form button[type=submit]").ClickAsync();
        await Expect(page.Locator(".banner[role=alert]")).ToBeFocusedAsync();
        await Expect(page.Locator(".banner[role=alert]")).ToBeInViewportAsync(new() { Ratio = 1 });
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_section_starts_under_the_header_on_a_phone()
    {
        IPage page = await panel.OpenAsync(PanelHost.Player, size: Phone);
        await page.GotoAsync("/profile#missions", new() { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.InRange(await page.EvaluateAsync<int>(Where), 15, 17);

        // A link on the page itself (the bell's)
        await page.EvaluateAsync("() => { scrollTo(0, 0); document.querySelector('details[data-bell]').open = true; location.hash = 'achievements'; }");
        await Expect(page.Locator(".pane[data-pane=achievements]")).ToBeFocusedAsync();
        await Expect(page.Locator("details[data-bell][open]")).ToHaveCountAsync(0);
        Assert.InRange(await page.EvaluateAsync<int>(Where), 15, 17);

        // A reload stays where it was read
        await page.EvaluateAsync("() => scrollTo(0, 100)");
        await page.WaitForTimeoutAsync(300);
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.InRange(await page.EvaluateAsync<double>("() => scrollY"), 90, 110);

        // With no section named, the page opens at its top
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.GotoAsync("/profile", new() { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.Equal(0, await page.EvaluateAsync<double>("() => scrollY"));
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_section_beside_its_list_moves_nothing()
    {
        IPage page = await panel.OpenAsync(PanelHost.Player);
        await page.GotoAsync("/profile?tab=tickets", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(page.Locator(".pane[data-pane=tickets]")).ToBeVisibleAsync();
        Assert.Equal("0 BODY", await page.EvaluateAsync<string>("() => scrollY + ' ' + document.activeElement.tagName"));
        await page.Context.CloseAsync();
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(390)]
    public async Task Without_JavaScript_every_section_is_there(int width)
    {
        IPage signedIn = await panel.OpenAsync(PanelHost.Player);
        await using IBrowserContext context = await signedIn.Context.Browser!.NewContextAsync(new()
        {
            BaseURL = panel.BaseUrl, StorageState = await signedIn.Context.StorageStateAsync(), JavaScriptEnabled = false, ViewportSize = new() { Width = width, Height = 800 }
        });
        IPage page = await context.NewPageAsync();
        await page.GotoAsync("/profile");
        ILocator panes = page.Locator(".me-body .pane");
        int count = await panes.CountAsync();
        Assert.True(count >= 6, $"{count} sections");
        for (int i = 0; i < count; i++)
        {
            await Expect(panes.Nth(i)).ToBeVisibleAsync();
            await Expect(panes.Nth(i).Locator("h2").First).ToBeVisibleAsync();
        }
        await Expect(page.Locator(".me-body .rail")).ToBeHiddenAsync();   // Its buttons do nothing here
        await signedIn.Context.CloseAsync();
    }

    // A finished achievement fades, but not its small grey print: the date on it couldn't be read
    [Fact]
    public async Task A_finished_achievement_can_be_read()
    {
        IPage page = await panel.OpenAsync(PanelHost.Player);
        await page.GotoAsync("/profile#achievements", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator date = page.Locator(".achievements .mission.done .mission-when").First;
        await Expect(date).ToBeVisibleAsync();
        Assert.Equal("1", await date.EvaluateAsync<string>("el => { let seen = 1; for (; el; el = el.parentElement) seen *= getComputedStyle(el).opacity; return String(seen); }"));
        await page.Context.CloseAsync();
    }

    // On a wide screen Privacy stays one column, in the middle with its title, and its lines aren't too long to follow
    [Fact]
    public async Task Privacy_is_one_column_in_the_middle_short_enough_to_read()
    {
        IPage page = await panel.OpenAsync(steamId: null, size: new() { Width = 1920, Height = 1000 });
        await page.GotoAsync("/privacy");
        Assert.InRange(await page.EvaluateAsync<double>("() => Math.max(...[...document.querySelectorAll('main p, main li')].map(line => line.getBoundingClientRect().width))"), 400, 960);
        double[] off = await page.EvaluateAsync<double[]>("() => [...document.querySelectorAll('.page-title, .prose')].map(e => { const r = e.getBoundingClientRect(); return Math.abs(r.left + r.right - document.documentElement.clientWidth) / 2; })");
        Assert.Equal(2, off.Length);   // The title and the text
        Assert.All(off, px => Assert.InRange(px, 0, 1));
        await page.Context.CloseAsync();
    }

    // A public profile's servers are all as large, the one they're on now too
    [Fact]
    public async Task The_server_someone_is_on_is_as_large_as_the_others()
    {
        IPage page = await panel.OpenAsync(steamId: null);
        await page.GotoAsync("/u/76561198000100000");   // Alex, who never leaves (FakeAgent); the other players come and go
        ILocator now = page.Locator(".pp-servers a.ind").First;
        await Expect(now).ToBeVisibleAsync();
        Assert.Equal(await page.Locator(".pp-servers").EvaluateAsync<string>("list => getComputedStyle(list).fontSize"), await now.EvaluateAsync<string>("a => getComputedStyle(a).fontSize"));
        await page.Context.CloseAsync();
    }
}
