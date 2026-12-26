using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// Where the keyboard is after something changed under it, and what a screen reader or a contrast theme is told
[Collection(PanelCollection.Name)]
public class KeyboardTests(PanelHost panel)
{
    // A button that's off while it sends has the focus again with the answer
    [Fact]
    public async Task Run_now_keeps_the_focus()
    {
        IPage page = await panel.OpenAsync();
        await page.RouteAsync("**/tasks?handler=Run", async route =>
        {
            await Task.Delay(400);
            await route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = "<p id=\"answered\">Done</p>" });
        });
        await page.GotoAsync("/tasks", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => document.querySelectorAll('input[name=servers]').forEach(box => { box.checked = true; })");
        ILocator run = page.Locator(".w-now-btn");
        await run.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#dlg")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(run).ToBeDisabledAsync();

        await Expect(page.Locator("#answered")).ToBeVisibleAsync();
        await Expect(run).ToBeFocusedAsync();
        await page.Context.CloseAsync();
    }

    // Next on the way to the last page is off once it's there: Previous has the focus then
    [Fact]
    public async Task Next_on_the_last_page_hands_the_focus_to_Previous()
    {
        IPage page = await panel.OpenAsync();
        const string Pager = "<div class=\"pager\"><button type=\"button\" id=\"prev-x\" {0}>Previous</button><button type=\"button\" id=\"next-x\" {1} hx-get=\"/moderate?handler=List&amp;page=2\" hx-target=\"closest [data-list]\" hx-swap=\"innerHTML\">Next</button></div>";
        await page.GotoAsync("/moderate#bans", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.RouteAsync("**/moderate?handler=List**", route => route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = string.Format(Pager, "", "disabled") }));
        await page.Locator("#mod-body .pane.on [data-list]").EvaluateAsync("(list, html) => { list.innerHTML = html; htmx.process(list); }", string.Format(Pager, "disabled", ""));
        await page.Locator("#next-x").FocusAsync();
        await page.Keyboard.PressAsync("Enter");

        await Expect(page.Locator("#prev-x")).ToBeFocusedAsync();
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Escape_from_the_Actions_menu_goes_back_to_its_button()
    {
        IPage page = await panel.OpenAsync(size: new() { Width = 800, Height = 900 });
        await page.GotoAsync("/moderate#live", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator menu = page.Locator("#mod-body .pane.on details.acts-menu:not(.single)").First, button = menu.Locator("summary");
        await button.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Tab");
        await Expect(menu.Locator(".acts-list button").First).ToBeFocusedAsync();

        await page.Keyboard.PressAsync("Escape");
        await Expect(menu).Not.ToHaveAttributeAsync("open", "");
        await Expect(button).ToBeFocusedAsync();
        await page.Context.CloseAsync();
    }

    // Moderate's side panel: after Claim, Unclaim or a comment the ticket is drawn again, and closed after the list was too
    [Fact]
    public async Task The_side_panel_keeps_the_keyboard()
    {
        IPage player = await panel.OpenAsync(PanelHost.Player);
        await player.GotoAsync("/report", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await player.Locator("#report-player").SelectOptionAsync(await player.Locator("#report-player optgroup option").Last.GetAttributeAsync("value") ?? "");
        await player.Locator("#report-reason").SelectOptionAsync("cheating");
        await player.Locator("#report-text").FillAsync("Spins on the spot, every round.");
        await player.Locator("form.ticket-form button[type=submit]").ClickAsync();
        await player.WaitForURLAsync("**/profile**");
        await player.Context.CloseAsync();

        IPage page = await panel.OpenAsync(size: new() { Width = 1400, Height = 900 });
        await page.GotoAsync("/moderate#reports", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator row = page.Locator("#mod-body .pane.on tr.row-link td.ticket-cell a").First;
        string address = await row.GetAttributeAsync("href") ?? "";
        await row.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        ILocator side = page.Locator("#ticket-peek"), claim = side.Locator("form[hx-post*='handler=Claim'] button");
        await Expect(side).ToBeFocusedAsync();
        await page.WaitForTimeoutAsync(200);   // htmx has its forms in hand

        foreach (string now in new[] { "Unclaim", "Claim" })
        {
            await claim.FocusAsync();
            await page.Keyboard.PressAsync("Enter");
            await Expect(claim).ToHaveTextAsync(now);
            await Expect(claim).ToBeFocusedAsync();
            await page.WaitForTimeoutAsync(200);
        }
        // What's being typed keeps the caret when the ticket changes under it
        ILocator comment = side.Locator("form.compose textarea");
        await comment.FillAsync("Watching");
        await page.EvaluateAsync("id => htmx.trigger(document.body, 'ticketChanged', { value: id })", address.Split('/')[^1]);
        await page.WaitForTimeoutAsync(500);
        await Expect(comment).ToBeFocusedAsync();
        await Expect(comment).ToHaveValueAsync("Watching");

        await page.RunAndWaitForResponseAsync(() => page.EvaluateAsync("() => htmx.trigger(document.body, 'refreshList')"), r => r.Url.Contains("handler=List"));
        await page.WaitForTimeoutAsync(300);
        await page.Keyboard.PressAsync("Escape");
        await Expect(side).ToBeHiddenAsync();
        await Expect(page.Locator($"#mod-body .pane.on td.ticket-cell a[href='{address}']")).ToBeFocusedAsync();
        await page.Context.CloseAsync();
    }

    // There and back with the arrows and Enter, in a browser whose arrows change a closed list in place
    [Fact]
    public async Task Arrow_keys_open_a_section_and_the_one_before_it_again()
    {
        IPage page = await panel.OpenAsync(size: new() { Width = 390, Height = 800 });
        await FrontTests.AlwaysDrawnAgainAsync(page);
        await page.GotoAsync("/servers/Production#maps", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator pick = page.Locator("select[data-go=section]:visible");
        await pick.FocusAsync();
        foreach (string section in new[] { "modes", "maps" })
        {
            await pick.EvaluateAsync("""
                (pick, section) => {
                    pick.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
                    pick.value = [...pick.options].find(o => o.dataset.section === section).value;
                    pick.dispatchEvent(new Event("change", { bubbles: true }));
                }
                """, section);
            // A refresh meanwhile leaves the choice alone
            await page.RunAndWaitForResponseAsync(() => page.EvaluateAsync("() => htmx.trigger(document.body, 'refresh')"), r => r.Url.Contains("handler=Live"));
            await page.WaitForTimeoutAsync(200);
            await pick.PressAsync("Enter");
            await Expect(page.Locator("#server-body .pane.on")).ToHaveAttributeAsync("data-pane", section);
        }
        await page.Context.CloseAsync();
    }

    // The Background menu opens above its button, and Tab goes from the button into it
    [Fact]
    public async Task Tab_goes_into_the_background_menu()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/stats", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("#bg-button").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Tab");

        Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('bg-menu').contains(document.activeElement)"));
        LocatorBoundingBoxResult menu = (await page.Locator("#bg-menu").BoundingBoxAsync())!, button = (await page.Locator("#bg-button").BoundingBoxAsync())!;
        Assert.True(menu.Y + menu.Height <= button.Y);
        await page.Context.CloseAsync();
    }

    // The bell says what it is as well as how many are new, and only the first once it's been opened
    [Fact]
    public async Task The_bell_says_what_it_is()
    {
        IPage page = await panel.OpenAsync(PanelHost.Player);
        await page.RouteAsync("**/bell", async route =>
        {
            IAPIResponse answer = await route.FetchAsync();
            await route.FulfillAsync(new() { Response = answer });
        });
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator bell = page.Locator(".bell-menu summary"), count = bell.Locator(".bell-count");
        string name = await bell.GetAttributeAsync("aria-label") ?? "";
        Assert.Equal(await count.CountAsync() == 0 ? "Notifications" : $"Notifications, {await count.TextContentAsync()} new", name);

        await bell.ClickAsync();
        await Expect(bell).ToHaveAttributeAsync("aria-label", "Notifications");
        await page.Context.CloseAsync();
    }

    // A saved form's message is in the page as it opens, which no screen reader reads out: it's said once the page is up
    [Fact]
    public async Task A_message_the_page_opens_with_is_read_out()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/site#servers", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("form[action$='handler=AgentUrl'] button[type=submit]").ClickAsync();
        ILocator toast = page.Locator("#toasts .toast.ok > span:not(.toast-ic)");
        await Expect(toast).ToBeVisibleAsync();

        await Expect(page.Locator("#said")).ToHaveTextAsync(await toast.TextContentAsync() ?? "");
        await page.Context.CloseAsync();
    }

    // The sticker pop-up on Skins (off in these tests, so its script runs on the part of the page it needs): the picked one
    // says so, and the keyboard stays in the pop-up when the button under it goes
    [Fact]
    public async Task The_sticker_pop_up_keeps_the_keyboard()
    {
        IPage page = await panel.OpenAsync();
        await page.RouteAsync("**/sticker-test", route => route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = """
            <!doctype html><html><body>
            <form id="skin-form"><input type="radio" name="paint" value="1" checked><input name="wear" value="0"><input name="seed"><input type="hidden" name="stickers" data-state="null"><input type="hidden" name="charm" data-state="null">
            <img id="skin-image" src="data:," alt=""><b id="skin-name"></b><input type="range" id="skin-slide" data-grades="a|b|c|d|e" min="0" max="1" step="0.01"><output id="skin-grade"></output>
            <div id="skin-slots" data-url="/sticker-list?x=1" data-sticker="Sticker" data-charm="Charm"><button type="button" class="slot" data-slot="0"></button></div></form>
            <dialog id="extra-dlg"><div id="extra-title"></div><div id="extra-now" hidden><img alt=""></div><input type="search" id="extra-search"><div id="extra-grid" data-failed="Failed"></div>
            <button type="button" id="extra-remove">Remove</button><button type="button" id="extra-all">Everywhere</button><button type="button" id="extra-done">Done</button></dialog>
            <script src="/js/panel.js"></script></body></html>
            """ }));
        await page.RouteAsync("**/sticker-list**", async route =>
        {
            bool more = route.Request.Url.Contains("from=2");
            await Task.Delay(200);
            string Item(int id) => $"<button type=\"button\" class=\"extra\" data-id=\"{id}\" data-name=\"S{id}\" data-image=\"data:,\"><b>S{id}</b></button>";
            await route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = more ? Item(3) + Item(4) : Item(1) + Item(2) + "<button type=\"button\" class=\"extra-more\" data-from=\"2\">Show more</button>" });
        });
        await page.GotoAsync("/sticker-test");
        await page.Locator(".slot").ClickAsync();
        ILocator first = page.Locator(".extra[data-id='1']"), more = page.Locator(".extra-more");
        await more.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator(".extra[data-id='3']")).ToBeFocusedAsync();

        await first.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(first).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(page.Locator(".extra[data-id='2']")).ToHaveAttributeAsync("aria-pressed", "false");

        await page.Locator("#extra-remove").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#extra-remove")).ToBeHiddenAsync();
        await Expect(page.Locator("#extra-done")).ToBeFocusedAsync();
        await Expect(first).ToHaveAttributeAsync("aria-pressed", "false");
        await page.Context.CloseAsync();
    }

    // A contrast theme drops fills and shadows: the open tab, section and range still look different from the others
    [Fact]
    public async Task Contrast_themes_show_whats_open()
    {
        IPage page = await panel.OpenAsync();
        await page.EmulateMediaAsync(new() { ForcedColors = ForcedColors.Active });
        async Task ShowsAsync(string path, string on, string off, string? part = null)
        {
            await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
            const string Lit = """
                (el, part) => {
                    const probe = document.body.appendChild(document.createElement("i"));
                    probe.style.forcedColorAdjust = "none";
                    probe.style.backgroundColor = "Highlight";
                    const highlight = getComputedStyle(probe).backgroundColor, look = getComputedStyle(el, part);
                    probe.remove();
                    return look.content !== "none" && (look.backgroundColor === highlight || look.borderBottomWidth !== "0px" && look.borderBottomColor === highlight);
                }
                """;
            Assert.True(await page.Locator(on).First.EvaluateAsync<bool>(Lit, part), $"{path}: {on} isn't marked");
            Assert.False(await page.Locator(off).First.EvaluateAsync<bool>(Lit, part), $"{path}: {off} is marked");
        }
        await ShowsAsync("/servers/Production#maps", ".side-link.on", ".side-link:not(.on)", "::before");
        await ShowsAsync("/stats", ".page-tabs .tab.on", ".page-tabs .tab:not(.on)");
        await ShowsAsync("/stats", ".site-top nav a.on", ".site-top nav a:not(.on)");
        await ShowsAsync("/server/Production", ".graph-range[aria-current]", ".graph-range:not([aria-current])");
        await page.Context.CloseAsync();
    }
}
