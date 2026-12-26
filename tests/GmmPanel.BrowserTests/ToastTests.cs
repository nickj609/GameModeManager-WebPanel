using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// The toasts with a pop-up open: over it, sharp, inside what the pop-up leaves reachable (so a screen reader hears them and
// their × works), whichever came first, and still there once the pop-up closes
[Collection(PanelCollection.Name)]
public class ToastTests(PanelHost panel)
{
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(390, 800)]
    public async Task Copied_shows_over_the_pop_up_it_came_from(int width, int height)
    {
        IPage page = await panel.OpenAsync(size: new() { Width = width, Height = height });
        var watch = new PageWatch(page, panel.BaseUrl);
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await page.GotoAsync("/site#servers", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("[data-dlg=gmm-Production]").ClickAsync();
        await page.Locator("#gmm-Production [data-copy]").ClickAsync();

        ILocator toast = page.Locator("#toasts .toast.ok");
        await Expect(toast).ToContainTextAsync("Copied");
        await ReachableAsync(page, toast, "Copied in a pop-up");
        await toast.Locator(".toast-close").ClickAsync();
        await Expect(toast).ToHaveCountAsync(0);
        // The pop-up itself is as it was, and closes as ever
        await Expect(page.Locator("#gmm-Production")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#gmm-Production")).ToBeHiddenAsync();
        await watch.AssertCleanAsync("Copied in a pop-up");
        await page.Context.CloseAsync();
    }

    // Answering a report: a refusal shows over the pop-up it was sent from, through the question in between
    [Fact]
    public async Task A_refused_answer_says_so_over_its_pop_up()
    {
        IPage player = await panel.OpenAsync(PanelHost.Player);
        await player.GotoAsync("/report", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await player.Locator("#report-player").SelectOptionAsync(await player.Locator("#report-player optgroup option").Nth(1).GetAttributeAsync("value") ?? "");
        await player.Locator("#report-reason").SelectOptionAsync("cheating");
        await player.Locator("#report-text").FillAsync("Walls, every round on A site.");
        await player.Locator("form.ticket-form button[type=submit]").ClickAsync();
        await player.WaitForURLAsync("**/profile**");
        string dialog = await player.Locator("dialog[id^=tdlg-]").First.GetAttributeAsync("id") ?? throw new InvalidOperationException("No report on My profile");
        await player.Context.CloseAsync();

        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/tickets/" + dialog["tdlg-".Length..], new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("[data-dlg=answer-dlg]").First.ClickAsync();
        await page.Locator("#answer-dlg select[name=pick]").SelectOptionAsync("close");
        ILocator comment = page.Locator("#answer-dlg textarea[name=comment]");
        await comment.EvaluateAsync("box => box.removeAttribute('maxlength')");
        await comment.FillAsync(new string('a', 5000));
        await page.Locator("#answer-dlg button[type=submit]").ClickAsync();
        await page.Locator("#dlg-actions button").Last.ClickAsync();

        ILocator toast = page.Locator("#toasts .toast.err");
        await Expect(toast).ToContainTextAsync("A comment is up to");
        await Expect(page.Locator("#answer-dlg")).ToBeVisibleAsync();
        await ReachableAsync(page, toast, "Refused answer");
        await page.Context.CloseAsync();
    }

    // A red toast stays until it's closed: with a pop-up opened after it, another one over that, both closed again, and one
    // that a refresh takes off the page while it's open
    [Fact]
    public async Task A_toast_outlives_the_pop_ups_opened_over_it()
    {
        IPage page = await panel.OpenAsync();
        var watch = new PageWatch(page, panel.BaseUrl);
        await page.GotoAsync("/site#servers", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => GmmPanel.toast('Still here', false)");
        ILocator toast = page.Locator("#toasts .toast.err");
        await ReachableAsync(page, toast, "Toast on the page");

        await page.Locator("[data-dlg=gmm-Test]").ClickAsync();
        await ReachableAsync(page, toast, "Toast before a pop-up");
        await page.Locator("#gmm-Test button.danger").ClickAsync();   // Remove: asks first, in a pop-up over this one
        await Expect(page.Locator("#dlg")).ToBeVisibleAsync();
        await ReachableAsync(page, toast, "Toast before two pop-ups");
        await page.Locator("#dlg .dlg-cancel").ClickAsync();
        await Expect(page.Locator("#dlg")).ToBeHiddenAsync();
        await ReachableAsync(page, toast, "Toast after the upper pop-up");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#gmm-Test")).ToBeHiddenAsync();
        await ReachableAsync(page, toast, "Toast after both pop-ups");
        Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('toasts').parentElement === document.body && !document.querySelector(':popover-open')"));

        await page.Locator("[data-dlg=gmm-Test]").ClickAsync();
        await page.EvaluateAsync("() => document.getElementById('gmm-Test').remove()");
        await ReachableAsync(page, toast, "Toast after its pop-up is gone");
        await toast.Locator(".toast-close").ClickAsync();
        await Expect(toast).ToHaveCountAsync(0);
        await watch.AssertCleanAsync("Toast and pop-ups");
        await page.Context.CloseAsync();
    }

    // Whole in the window, the topmost thing where it is (the page behind a modal pop-up is never found there), and in the
    // pop-up on top, as everything outside it is hidden from a screen reader
    private static async Task ReachableAsync(IPage page, ILocator toast, string name)
    {
        await Expect(toast).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => !document.getElementById('toasts').getAnimations({ subtree: true }).some(a => a.animationName === 'toast-in' && a.playState === 'running')");
        string[] problems = await toast.EvaluateAsync<string[]>("""
            toast => {
              const found = [], box = toast.getBoundingClientRect();
              if (box.left < 0 || box.top < 0 || box.right > innerWidth || box.bottom > innerHeight) found.push(`outside the window (${Math.round(box.left)},${Math.round(box.top)} to ${Math.round(box.right)},${Math.round(box.bottom)})`);
              for (const x of [0.05, 0.5, 0.95]) {
                const hit = document.elementFromPoint(box.left + box.width * x, box.top + box.height / 2);
                if (!hit || !toast.contains(hit)) found.push(`under ${hit ? hit.tagName + '#' + hit.id : 'nothing'} at ${x}`);
              }
              const open = [...document.querySelectorAll('dialog:modal')];
              if (open.length && !open.some(d => d.contains(toast))) found.push('outside the pop-up');
              return found;
            }
            """);
        if (problems.Length > 0)
            await PageWatch.FailAsync(page, name, problems);
    }
}
