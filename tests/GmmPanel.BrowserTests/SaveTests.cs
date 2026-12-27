using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// What Enter presses in the staff's forms, and Appearance's Save, which stays in sight
[Collection(PanelCollection.Name)]
public class SaveTests(PanelHost panel)
{
    private static readonly ViewportSize Desktop = new() { Width = 1440, Height = 900 };
    private static readonly ViewportSize Phone = new() { Width = 390, Height = 844 };

    // Enter in a field presses the form's first submit button, hidden ones and those outside it with form="..." included. So
    // that's the main one, never one that resets or removes. A colour or a file box opens its picker instead
    [Theory]
    [InlineData("/site")]
    [InlineData("/tasks")]
    [InlineData("/overview")]
    [InlineData("/moderate")]
    [InlineData("/audit")]
    [InlineData("/servers/Production")]
    [InlineData("/servers/Production/admin")]
    [InlineData("/players/" + PanelHost.Player)]
    public async Task Enter_presses_a_forms_main_button(string path)
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
        string[] wrong = await page.EvaluateAsync<string[]>("""
            () => [...document.forms].flatMap(form => {
                const parts = [...form.elements], buttons = parts.filter(e => e.matches('button') ? e.type === 'submit' : e.matches('input[type=submit]'));
                const typed = parts.some(e => e.matches('input:not([type=hidden], [type=color], [type=file], [type=range], [type=button], [type=submit])'));
                const main = buttons.find(b => b.classList.contains('primary')), first = buttons[0];
                return typed && first && buttons.length > 1 && (main ? first !== main : first.matches('.danger, [data-confirm]'))
                    ? [`${form.id || form.getAttribute('action')}: ${first.textContent.trim()}`] : [];
            })
            """);
        Assert.Empty(wrong);
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Enter_in_Appearance_saves()
    {
        IPage page = await panel.OpenAsync();
        bool asked = false;
        page.Dialog += async (_, dialog) => { asked = true; await dialog.AcceptAsync(); };
        foreach (string tagline in new[] { "Since 2020", "" })
        {
            await page.GotoAsync("/site#look", new() { WaitUntil = WaitUntilState.NetworkIdle });
            ILocator field = page.Locator("#look-form input[name=tagline]");
            await field.FillAsync(tagline);
            await field.PressAsync("Enter");
            await Expect(page.Locator("#toasts")).ToContainTextAsync("Appearance saved.");
            await Expect(field).ToHaveValueAsync(tagline);
        }
        Assert.False(asked);   // Saved, so nothing is lost by leaving
        await page.Context.CloseAsync();
    }

    // With a later time picked, Enter schedules the task: Run now is only out of sight
    [Fact]
    public async Task Enter_in_a_later_task_schedules_it()
    {
        IPage page = await panel.OpenAsync();
        var asked = new List<string>();
        await page.RouteAsync("**/tasks?handler=*", route =>
        {
            if (route.Request.Method != "POST")
                return route.ContinueAsync();
            asked.Add(route.Request.Url.Split('=')[^1]);
            return route.FulfillAsync(new() { Status = 200, ContentType = "text/html", Body = "" });
        });
        await page.GotoAsync("/tasks", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("#task-servers > summary").ClickAsync();
        await page.Locator("#task-servers [data-check-all]").CheckAsync();
        await page.Locator("#task-servers > summary").ClickAsync();
        await page.Locator(".task-form select[name=when]").SelectOptionAsync("daily");
        await page.Locator(".task-form input[name=time]").PressAsync("Enter");
        await page.WaitForTimeoutAsync(500);
        Assert.Equal(["Schedule"], asked);
        await Expect(page.Locator("dialog[open]")).ToHaveCountAsync(0);   // Not "Run now?"

        await page.Locator(".task-form select[name=when]").SelectOptionAsync("now");
        await page.Locator(".task-form .w-now-btn").ClickAsync();
        await Expect(page.Locator("dialog[open]")).ToContainTextAsync("Run now?");
        await page.Context.CloseAsync();
    }

    // Save is in sight from the top of the long form, and no field ends up under it
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Appearances_Save_stays_in_sight_and_covers_no_field(bool phone)
    {
        IPage page = await panel.OpenAsync(size: phone ? Phone : Desktop);
        await page.GotoAsync("/site#look", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(page.Locator(".look-buttons .primary")).ToBeInViewportAsync(new() { Ratio = 1 });
        string[] covered = await page.EvaluateAsync<string[]>("""
            () => {
                const bar = document.querySelector('.look-buttons'), under = [];
                const fields = [...bar.parentElement.querySelectorAll('input:not([type=hidden]), select, textarea, button')].filter(e => !bar.contains(e) && e.offsetParent);
                for (const field of fields) {
                    window.scrollTo(0, 0);
                    field.focus({ focusVisible: true });
                    const box = field.getBoundingClientRect();
                    // The top of a tall text box is what shows
                    if (Math.min(box.bottom, box.top + 40) > bar.getBoundingClientRect().top) under.push(field.name || field.textContent.trim());
                }
                return fields.length ? under : ['no fields'];
            }
            """);
        Assert.Empty(covered);

        // At the end the bar is the form's last line, under the last field
        await page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");
        Assert.True(await page.EvaluateAsync<bool>("""
            () => { const bar = document.querySelector('.look-buttons'), before = bar.previousElementSibling; return bar.getBoundingClientRect().top >= before.getBoundingClientRect().bottom && bar.getBoundingClientRect().bottom < innerHeight; }
            """));
        await page.Context.CloseAsync();
    }
}
