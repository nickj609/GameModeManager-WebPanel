using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// Site settings, a form that's refused: it's open again with what was typed and why it wasn't saved, ready to be put right
[Collection(PanelCollection.Name)]
public class RefusedFormTests(PanelHost panel)
{
    private const string Rules = "## General\n[heart] Be \"kind\" <b>&</b> fair\nNo spam | mute";   // A mute needs a length

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(390, 800)]
    public async Task Rules_with_a_wrong_step_are_open_again_as_typed(int width, int height)
    {
        IPage page = await panel.OpenAsync(size: new() { Width = width, Height = height });
        var watch = new PageWatch(page, panel.BaseUrl);
        await page.GotoAsync("/site#pages", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("[data-dlg=page-dlg-rules]").ClickAsync();
        ILocator dialog = page.Locator("#page-dlg-rules"), text = dialog.Locator("textarea[name=text]"), about = dialog.Locator("textarea[name=about]");
        string saved = await text.InputValueAsync();
        await text.FillAsync(Rules);
        await about.FillAsync("How we play here");
        await dialog.Locator("input[name=newTab]").CheckAsync();
        await dialog.Locator("button.primary").ClickAsync();

        ILocator why = dialog.Locator(".banner[role=alert]");
        await Expect(why).ToContainTextAsync("Rule 2 can't be saved.");
        await Expect(why).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(page.Locator(".banner[role=alert]")).ToHaveCountAsync(1);
        await Expect(text).ToHaveValueAsync(Rules);
        await Expect(about).ToHaveValueAsync("How we play here");
        await Expect(dialog.Locator("input[name=newTab]")).ToBeCheckedAsync();
        await watch.AssertCleanAsync("Refused rules");

        // Put right and sent again, from the page as it came back. As it was in the end, for the other tests
        await text.FillAsync(Rules + " 1d");
        await dialog.Locator("button.primary").ClickAsync();
        await Expect(page.Locator("#toasts")).ToContainTextAsync("is saved at /rules");
        await page.Locator("[data-dlg=page-dlg-rules]").ClickAsync();
        await Expect(text).ToHaveValueAsync(Rules + " 1d");
        await text.FillAsync(saved);
        await about.FillAsync("");
        await dialog.Locator("input[name=newTab]").UncheckAsync();
        await dialog.Locator("button.primary").ClickAsync();
        await Expect(page.Locator("#toasts")).ToContainTextAsync("is saved at /rules");
        await page.Context.CloseAsync();
    }

    // In a section rather than a pop-up: the section is open, whichever was open last, and a box that was unticked stays so
    [Fact]
    public async Task A_sections_form_is_as_it_was_sent()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/site#integrations", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator form = page.Locator("form[action$='handler=Integrations']");
        await form.Locator("input[name=feature-ranks]").UncheckAsync();
        await form.Locator("select[name=seasonTop]").SelectOptionAsync(new SelectOptionValue { Index = 0 });
        string top = await form.Locator("select[name=seasonTop]").InputValueAsync();
        await form.Locator("input[name=publicUrl]").FillAsync("http://example.gg");
        await page.EvaluateAsync("localStorage.setItem('gmm.tab.site', 'look')");
        await form.Locator("button.primary").ClickAsync();

        ILocator why = page.Locator("[data-pane=integrations] .banner[role=alert]");
        await Expect(why).ToContainTextAsync("The public address is the panel's https address alone");
        await Expect(why).ToBeInViewportAsync(new() { Ratio = 1 });
        await Expect(why).ToBeFocusedAsync();
        await Expect(form.Locator("input[name=publicUrl]")).ToHaveValueAsync("http://example.gg");
        await Expect(form.Locator("input[name=feature-ranks]")).Not.ToBeCheckedAsync();
        await Expect(form.Locator("input[name=feature-store]")).ToBeCheckedAsync();
        await Expect(form.Locator("select[name=seasonTop]")).ToHaveValueAsync(top);

        // Not saved, so leaving asks as before
        string asked = "";
        page.Dialog += async (_, dialog) => { asked = dialog.Type; await dialog.AcceptAsync(); };
        await form.Locator("input[name=publicUrl]").ClickAsync();
        await page.ReloadAsync();   // Its address is the page's own again, so opening that would stay on it
        Assert.Equal("beforeunload", asked);
        await Expect(form.Locator("input[name=feature-ranks]")).ToBeCheckedAsync();
        await page.Context.CloseAsync();
    }

    // Several forms post to the same handler: the text goes back into the one it was typed in. A server's own, with fields
    // outside the form, and the one that adds a server, given an ID that's taken
    [Fact]
    public async Task What_was_typed_goes_back_into_its_own_form()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/site#servers", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("[data-dlg=gmm-Test]").ClickAsync();
        ILocator dialog = page.Locator("#gmm-Test");
        await dialog.Locator("textarea[name=about]").FillAsync("Scrims every evening.");
        await dialog.Locator("input[name=tags]").FillAsync("a, b, c, d, e, f, g, h, i, j, k, l");
        await dialog.Locator(".details-links button.primary").ClickAsync();
        await Expect(dialog.Locator(".banner[role=alert]")).ToBeVisibleAsync();
        await Expect(dialog.Locator("textarea[name=about]")).ToHaveValueAsync("Scrims every evening.");
        await Expect(page.Locator("#gmm-Production")).ToBeHiddenAsync();
        await Expect(page.Locator("#gmm-Production textarea[name=about]")).ToHaveValueAsync("");

        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator add = page.Locator("form:has(input[name=add])");
        await add.Locator("input[name=label]").FillAsync("Another casual");
        await add.Locator("input[name=server]").FillAsync("Production");
        await add.Locator("button.primary").ClickAsync();
        await Expect(page.Locator("[data-pane=servers] > .banner[role=alert]")).ToContainTextAsync("Production is taken.");
        await Expect(add.Locator("input[name=label]")).ToHaveValueAsync("Another casual");
        await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await page.Context.CloseAsync();
    }

    // The webhook's address is a secret: typed wrong, its box is empty again and only the ticks come back
    [Fact]
    public async Task A_refused_webhook_address_is_typed_again()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/site#discord", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator form = page.Locator("form.discord-form");
        await form.Locator("input[name=actions]").CheckAsync();
        await form.Locator("input[name=url]").FillAsync("https://example.com/api/webhooks/123/example-secret");
        await form.Locator("button.primary").ClickAsync();
        await Expect(page.Locator("[data-pane=discord] .banner[role=alert]")).ToContainTextAsync("That isn't a Discord webhook address");
        await Expect(form.Locator("input[name=actions]")).ToBeCheckedAsync();
        await Expect(form.Locator("input[name=url]")).ToHaveValueAsync("");
        Assert.DoesNotContain("example-secret", await page.ContentAsync());
        await page.Context.CloseAsync();
    }
}
