using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// What panel.js does over time or under a hurried hand, which a look at the finished page doesn't show
[Collection(PanelCollection.Name)]
public class ScriptTests(PanelHost panel)
{
    // Every return to the tab once left one more drawing of the background's dust running beside the others
    [Fact]
    public async Task The_background_draws_once_a_frame_however_often_the_tab_was_left()
    {
        IPage page = await panel.OpenAsync(steamId: null);
        await page.AddInitScriptAsync("""
            (() => {
                const ask = window.requestAnimationFrame.bind(window);
                let hidden = false;
                window.asked = 0;
                window.ask = ask;
                window.requestAnimationFrame = f => { window.asked++; return ask(f); };
                Object.defineProperty(document, "hidden", { get: () => hidden });
                window.leave = away => { hidden = away; document.dispatchEvent(new Event("visibilitychange")); };
            })();
            """);
        await page.GotoAsync("/server/Production", new() { WaitUntil = WaitUntilState.NetworkIdle });
        // A drawn room: the only backgrounds with dust
        await page.EvaluateAsync("() => { localStorage.setItem('gmm.motion', 'on'); localStorage.setItem('gmm.bg', JSON.parse(document.getElementById('bg').dataset.backgrounds).find(b => b.kind === 'room').id); }");
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });

        double each = await page.EvaluateAsync<double>("""
            async () => {
                for (let i = 0; i < 8; i++) { leave(true); leave(false); }
                const frame = () => new Promise(done => ask(done));
                await frame(); await frame();
                asked = 0;
                for (let i = 0; i < 20; i++) await frame();
                return asked / 20;
            }
            """);

        Assert.InRange(each, 0.5, 1.5);
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task A_double_click_sends_a_form_once()
    {
        IPage page = await panel.OpenAsync(steamId: PanelHost.Player);
        int sent = 0;

        await page.RouteAsync("**/report**", async route =>
        {
            if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
            Interlocked.Increment(ref sent);
            await Task.Delay(1000);
            await route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = "<title>Sent</title>" });
        });
        await page.GotoAsync("/report", new() { WaitUntil = WaitUntilState.NetworkIdle });

        // The second press comes while the first is on its way
        await page.EvaluateAsync("() => { const form = document.querySelector('main form[method=post]'); form.noValidate = true; setTimeout(() => form.requestSubmit(), 100); setTimeout(() => form.requestSubmit(), 400); }");
        await page.WaitForFunctionAsync("() => document.title === 'Sent'");

        Assert.Equal(1, sent);
        await page.Context.CloseAsync();
    }

    // The page that answers a form in Site settings: reloading it opens it again, and doesn't send the form again
    [Fact]
    public async Task Reloading_after_a_save_does_not_save_again()
    {
        IPage page = await panel.OpenAsync();
        int sent = 0;
        page.Request += (_, request) => { if (request.Method == "POST" && request.Url.Contains("handler=AgentUrl")) Interlocked.Increment(ref sent); };
        await page.GotoAsync("/site#servers", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => { window.before = true; document.querySelector('form[action*=AgentUrl]').requestSubmit(); }");
        await page.WaitForFunctionAsync("() => !window.before && document.readyState === 'complete'");
        Assert.Equal(1, sent);
        Assert.DoesNotContain("handler=", page.Url);

        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });

        Assert.Equal(1, sent);
        Assert.Contains("/site", page.Url);
        await page.Context.CloseAsync();
    }

    // The arrows change a closed list in place: the page opens on Enter, not on the first arrow
    [Fact]
    public async Task Arrow_keys_pick_a_server_and_Enter_opens_it()
    {
        IPage page = await panel.OpenAsync(size: new() { Width = 390, Height = 800 });
        await page.GotoAsync("/servers/Production", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator pick = page.Locator("select[data-go=server]");
        await pick.FocusAsync();

        await page.EvaluateAsync("""
            () => {
                const pick = document.querySelector("select[data-go=server]");
                pick.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
                pick.value = [...pick.options].find(o => o.value.includes("Test")).value;
                pick.dispatchEvent(new Event("change", { bubbles: true }));
            }
            """);
        await page.WaitForTimeoutAsync(300);
        Assert.Contains("/servers/Production", page.Url);

        await pick.PressAsync("Enter");
        await page.WaitForURLAsync("**/servers/Test**");
        await page.Context.CloseAsync();
    }

    // A list drawn again under an open question lost the form it was about: Yes then did nothing
    [Fact]
    public async Task A_list_waits_while_a_question_is_open()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/tasks", new() { WaitUntil = WaitUntilState.NetworkIdle });
        async Task RefreshAsync() => await page.RunAndWaitForResponseAsync(() => page.EvaluateAsync("() => htmx.trigger(document.body, 'refreshJobs')"), r => r.Url.Contains("handler=Jobs"));

        await page.EvaluateAsync("() => { document.getElementById('jobs').append(Object.assign(document.createElement('i'), { id: 'old' })); document.getElementById('dlg').showModal(); }");
        await RefreshAsync();
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(1, await page.Locator("#old").CountAsync());

        await page.EvaluateAsync("() => document.getElementById('dlg').close()");
        await RefreshAsync();
        await page.WaitForFunctionAsync("() => !document.getElementById('old')");
        await page.Context.CloseAsync();
    }

    // Enter while the results are still the last search's: the first of the new ones opens, not of the old
    [Fact]
    public async Task Enter_opens_what_was_typed_last()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/overview", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Keyboard.PressAsync("Control+k");
        ILocator box = page.Locator("#palette-input");
        await box.FillAsync("Production");
        await page.WaitForFunctionAsync("() => /Production/.test(document.querySelector('#search-results .search-hit')?.textContent)");

        await box.FillAsync("Test");
        await box.PressAsync("Enter");

        await page.WaitForURLAsync(url => url.Contains("Test"));
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task The_phone_menus_search_says_how_many_it_found()
    {
        IPage page = await panel.OpenAsync(size: new() { Width = 390, Height = 800 });
        await page.GotoAsync("/overview", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => { const box = document.querySelector('.drawer-search input'); box.value = 'Production'; box.dispatchEvent(new Event('input', { bubbles: true })); }");

        await page.WaitForFunctionAsync("() => /^[0-9]+ results?$/.test(document.getElementById('drawer-said').textContent)");
        await page.Context.CloseAsync();
    }

    // Selecting text in a pop-up and letting go of the mouse beside it closed it
    [Fact]
    public async Task Only_a_click_begun_outside_closes_a_pop_up()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/overview", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("""
            () => {
                const dialog = Object.assign(document.createElement("dialog"), { id: "try", className: "ticket-dlg", innerHTML: "<p id='words'>Example words</p>" });
                document.body.append(dialog);
                dialog.showModal();
            }
            """);
        LocatorBoundingBoxResult words = (await page.Locator("#words").BoundingBoxAsync())!;

        await page.Mouse.MoveAsync(words.X + 5, words.Y + 5);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(5, 5);
        await page.Mouse.UpAsync();
        Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('try').open"));

        await page.Mouse.ClickAsync(5, 5);
        Assert.False(await page.EvaluateAsync<bool>("() => document.getElementById('try').open"));
        await page.Context.CloseAsync();
    }
}
