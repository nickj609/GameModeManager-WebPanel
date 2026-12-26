using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// What a page does when things cross: a redraw under a question, a server that comes back, a form that was stopped, a
// search closed too soon
[Collection(PanelCollection.Name)]
public class FrontTests(PanelHost panel)
{
    // Unban by keyboard: the row goes, and the keyboard is on the list, not at the top of the page
    [Fact]
    public async Task A_row_that_goes_leaves_the_keyboard_on_its_list()
    {
        IPage page = await panel.OpenAsync();
        await page.RouteAsync("**/moderate?handler=Moderate**", route => route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Headers = new Dictionary<string, string> { ["HX-Trigger"] = "{\"refreshList\":true}" }, Body = "" }));
        await page.GotoAsync("/moderate#bans", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator list = page.Locator("#mod-body .pane.on [data-list]");
        await list.Locator("form.row-act button[type=submit]").First.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        ILocator yes = page.Locator("#dlg-actions button").Last;
        await Expect(yes).ToBeVisibleAsync();
        await yes.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await page.WaitForTimeoutAsync(300);
        Assert.True(await list.EvaluateAsync<bool>("list => list.contains(document.activeElement)"));
        await page.Context.CloseAsync();
    }

    // Down picks the first result, more is typed, Enter: not the one picked for the words before
    [Fact]
    public async Task Typing_on_unpicks_the_result()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Keyboard.PressAsync("Control+k");
        ILocator box = page.Locator("#palette-input");
        await box.FillAsync("st");
        await Expect(page.Locator("#search-results .search-hit").First).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await Expect(page.Locator("#search-results .search-hit.on")).ToHaveCountAsync(1);
        await page.RouteAsync("**/search**", async route => { await Task.Delay(1500); await route.ContinueAsync(); });
        await box.PressSequentiallyAsync("ore");
        await Expect(page.Locator("#search-results .search-hit.on")).ToHaveCountAsync(0);
        await page.Context.CloseAsync();
    }

    // Unban someone, open the next one's question before the answer is back: the list waits for it, and Yes still sends
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_list_waits_for_the_question_about_its_row(bool yes)
    {
        IPage page = await panel.OpenAsync();
        var watch = new PageWatch(page, panel.BaseUrl);
        int sent = 0;
        await page.RouteAsync("**/moderate?handler=Moderate**", async route =>
        {
            if (Interlocked.Increment(ref sent) == 1)
                await Task.Delay(1500);
            await route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Headers = new Dictionary<string, string> { ["HX-Trigger"] = "{\"refreshList\":true}" }, Body = "" });
        });
        await page.GotoAsync("/moderate#bans", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator list = page.Locator("#mod-body .pane.on [data-list]"), unban = list.Locator("form.row-act button[type=submit]");
        await unban.First.ClickAsync();
        await page.Locator("#dlg-actions button").Last.ClickAsync();

        await list.EvaluateAsync("list => list.append(Object.assign(document.createElement('i'), { id: 'old' }))");
        await page.RunAndWaitForResponseAsync(() => unban.Nth(1).ClickAsync(), r => r.Url.Contains("handler=List"));
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator("#dlg")).ToBeVisibleAsync();
        await Expect(page.Locator("#old")).ToHaveCountAsync(1);

        ILocator answers = page.Locator("#dlg-actions button");
        await (yes ? answers.Last : answers.First).ClickAsync();
        await Expect(page.Locator("#old")).ToHaveCountAsync(0);   // Drawn once the question is gone
        Assert.Equal(yes ? 2 : 1, sent);
        await watch.AssertCleanAsync("Question over a list");
        await page.Context.CloseAsync();
    }

    // Every refresh of a server's page draws it again, as if something had changed (it asks with an old revision)
    internal static Task AlwaysDrawnAgainAsync(IPage page) =>
        page.RouteAsync("**/servers/**handler=Live**", route => route.ContinueAsync(new() { Url = System.Text.RegularExpressions.Regex.Replace(route.Request.Url, "rev=[^&]*", "rev=old") }));

    // A setting's follow-up question held the refresh back, and its switch showed the old state until the next one
    [Fact]
    public async Task A_server_is_drawn_again_as_its_question_closes()
    {
        IPage page = await panel.OpenAsync();
        await AlwaysDrawnAgainAsync(page);
        await page.GotoAsync("/servers/Production#settings", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => { document.getElementById('server-body').dataset.old = '1'; document.getElementById('dlg').showModal(); }");
        await page.WaitForResponseAsync(r => r.Url.Contains("handler=Live"));
        await page.WaitForTimeoutAsync(300);
        await Expect(page.Locator("#server-body[data-old]")).ToHaveCountAsync(1);

        await page.EvaluateAsync("() => document.getElementById('dlg').close()");
        await Expect(page.Locator("#server-body[data-old]")).ToHaveCountAsync(0, new() { Timeout = 2000 });
        await page.Context.CloseAsync();
    }

    // The command box is kept over a refresh: opened while the server was away, it's on once the server is back, with what was
    // typed. And off again when the server goes
    [Fact]
    public async Task The_command_box_follows_the_server()
    {
        IPage page = await panel.OpenAsync();
        await AlwaysDrawnAgainAsync(page);
        await page.GotoAsync("/servers/Production/admin#console", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator box = page.Locator("#con-input-Production");
        await Expect(box).ToBeEnabledAsync();
        string hint = await box.GetAttributeAsync("placeholder") ?? "";
        await box.EvaluateAsync("box => { box.disabled = true; box.placeholder = 'Not available'; box.value = 'status'; }");

        await Expect(box).ToBeEnabledAsync(new() { Timeout = 8000 });   // With the next refresh
        await Expect(box).ToHaveAttributeAsync("placeholder", hint);
        await Expect(box).ToHaveValueAsync("status");

        await page.RouteAsync("**/servers/Production/admin?handler=Live**", async route =>
        {
            IAPIResponse answer = await route.FetchAsync(new() { Url = System.Text.RegularExpressions.Regex.Replace(route.Request.Url, "rev=[^&]*", "rev=old") });
            await route.FulfillAsync(new() { Response = answer, Body = (await answer.TextAsync()).Replace("data-off=\"false\"", "data-off=\"true\"") });
        });
        await Expect(box).ToBeDisabledAsync(new() { Timeout = 8000 });
        await page.Context.CloseAsync();
    }

    // "Leave page?" and Stay: the next Save asks again, instead of doing nothing for 10 seconds. Restore asks too, a download doesn't
    [Fact]
    public async Task Staying_on_the_page_leaves_Save_working()
    {
        IPage page = await panel.OpenAsync();
        int asked = 0;
        page.Dialog += async (_, dialog) => { Interlocked.Increment(ref asked); await dialog.DismissAsync(); };
        await page.GotoAsync("/site#retention", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator keep = page.Locator("form[action$='handler=Retention'] select").First;
        await keep.FocusAsync();
        await keep.SelectOptionAsync(new SelectOptionValue { Index = await keep.EvaluateAsync<int>("list => list.selectedIndex === 0 ? 1 : 0") });
        await page.EvaluateAsync("() => { location.hash = 'servers'; }");
        ILocator save = page.Locator("form[action$='handler=AgentUrl'] button[type=submit]");

        await save.ClickAsync();
        await page.WaitForTimeoutAsync(500);
        Assert.Equal(1, asked);
        await save.ClickAsync();
        await page.WaitForTimeoutAsync(500);
        Assert.Equal(2, asked);

        await page.EvaluateAsync("() => { const form = document.querySelector('.restore-form'); form.noValidate = true; form.dataset.confirmed = '1'; form.requestSubmit(form.querySelector('button')); }");
        await page.WaitForTimeoutAsync(500);
        Assert.Equal(3, asked);
        await page.EvaluateAsync("() => document.querySelector('form.audit-export[data-no-guard]').requestSubmit()");
        await page.WaitForTimeoutAsync(500);
        Assert.Equal(3, asked);
        Assert.Contains("/site", page.Url);
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_search_closed_before_its_results_opens_nothing()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/overview", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Keyboard.PressAsync("Control+k");
        await page.WaitForTimeoutAsync(500);   // The empty box's own results
        await page.RouteAsync("**/search?**", async route => { await Task.Delay(800); await route.ContinueAsync(); });
        ILocator box = page.Locator("#palette-input");
        await box.FillAsync("Test");
        await box.PressAsync("Enter");
        await page.RunAndWaitForResponseAsync(() => box.PressAsync("Escape"), r => r.Url.Contains("/search"));

        await page.WaitForTimeoutAsync(500);
        Assert.EndsWith("/overview", page.Url.Split('#')[0]);
        await Expect(page.Locator("#search-dlg")).ToBeHiddenAsync();
        await page.Context.CloseAsync();
    }

    // Plain http has no clipboard API: from a pop-up the old way copied nothing, and still said "Copied"
    [Fact]
    public async Task Copy_without_the_clipboard_API_copies_from_a_pop_up()
    {
        IPage page = await panel.OpenAsync();
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await page.AddInitScriptAsync("window.clip = navigator.clipboard; Object.defineProperty(navigator, 'clipboard', { value: undefined }); ");
        await page.GotoAsync("/site#servers", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => clip.writeText('before')");
        await page.Locator("[data-dlg=gmm-Production]").ClickAsync();
        ILocator copy = page.Locator("#gmm-Production [data-copy]").First;
        string text = await copy.EvaluateAsync<string>("button => document.getElementById(button.dataset.copy).textContent");
        await copy.ClickAsync();

        await Expect(page.Locator("#toasts .toast.ok")).ToContainTextAsync("Copied");
        Assert.Equal(text.ReplaceLineEndings("\n"), (await page.EvaluateAsync<string>("() => clip.readText()")).ReplaceLineEndings("\n"));
        await Expect(copy).ToBeFocusedAsync();
        await page.Context.CloseAsync();
    }

    // Opened on a section, a slow device drew the server's header and Overview first, then jumped
    [Fact]
    public async Task A_page_opened_on_a_section_shows_only_that_one()
    {
        IPage page = await panel.OpenAsync();
        await page.RouteAsync("**/js/panel.js**", async route => { await Task.Delay(1000); await route.ContinueAsync(); });
        await page.GotoAsync("/servers/Production#settings", new() { WaitUntil = WaitUntilState.Commit });
        await Expect(page.Locator("#server-body .spot-banner")).ToBeAttachedAsync();
        await page.Locator(".staff-side").WaitForAsync();   // The page is drawn, its script still on the way
        await Expect(page.Locator("#server-body .spot-banner")).ToBeHiddenAsync(new() { Timeout = 100 });
        await Expect(page.Locator("#server-body .pane[data-pane=overview]")).ToBeHiddenAsync(new() { Timeout = 100 });

        await Expect(page.Locator("#server-body .pane[data-pane=settings]")).ToBeVisibleAsync();
        await page.Context.CloseAsync();

        // Without the script it's all there once the page has loaded
        page = await panel.OpenAsync();
        await page.RouteAsync("**/js/panel.js**", route => route.AbortAsync());
        await page.GotoAsync("/servers/Production#settings");
        await Expect(page.Locator("#server-body .pane[data-pane=overview]")).ToBeVisibleAsync();
        await page.Context.CloseAsync();
    }

    // Skip to content's #main isn't a section: the open one stays, whatever another tab opened last
    [Fact]
    public async Task Skip_to_content_keeps_the_section()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/servers/Production#settings", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => localStorage.setItem('gmm.tab', 'maps')");
        await page.Locator(".skip-link").FocusAsync();
        await page.Keyboard.PressAsync("Enter");

        await Expect(page.Locator("#main")).ToBeFocusedAsync();
        await Expect(page.Locator("#server-body .pane.on")).ToHaveAttributeAsync("data-pane", "settings");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("#settings$"));
        await page.Context.CloseAsync();
    }
}
