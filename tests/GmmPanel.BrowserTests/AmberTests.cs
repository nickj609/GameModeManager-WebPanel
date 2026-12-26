using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// Amber, not red, for what isn't a failure: a task done on some of its servers, and Setup waiting for a server to connect
[Collection(PanelCollection.Name)]
public class AmberTests(PanelHost panel)
{
    [Fact]
    public async Task Partly_done_and_waiting_are_amber()
    {
        await panel.AddServerAsync("Silent");   // On the list, and never connected
        try
        {
            IPage page = await panel.OpenAsync();
            await page.GotoAsync("/tasks", new() { WaitUntil = WaitUntilState.NetworkIdle });
            string caution = await page.EvaluateAsync<string>("() => { const probe = document.createElement('i'); document.body.append(probe); probe.className = 'probe'; probe.style.color = 'var(--caution)'; const color = getComputedStyle(probe).color; probe.remove(); return color; }");
            await page.EvaluateAsync($"() => {{ htmx.ajax('POST', '/tasks?handler=Run', {{ swap: 'none', values: {{ kind: 'restart', servers: ['{PanelHost.Servers[0].Name}', 'Silent'] }} }}); }}");

            ILocator toast = page.Locator("#toasts .toast");
            await Expect(toast).ToContainTextAsync("Done on 1 of 2 servers.");
            await Expect(toast).ToHaveCSSAsync("border-left-color", caution);
            await Expect(toast.Locator(".toast-ic svg")).ToHaveCSSAsync("color", caution);
            LocatorBoundingBoxResult icon = (await toast.Locator(".toast-ic svg").BoundingBoxAsync())!;
            Assert.Equal((16, 16), ((int)icon.Width, (int)icon.Height));
            // It stays until it's closed: its only animation is the one that brings it in
            await Expect(toast).ToHaveCSSAsync("animation-name", "toast-in");

            await page.GotoAsync("/setup?server=Silent");
            ILocator waiting = page.Locator(".setup-wait .ind");
            await Expect(waiting).ToHaveTextAsync("Waiting for the server to connect");
            Assert.Equal(caution, await waiting.EvaluateAsync<string>("dot => getComputedStyle(dot, '::before').backgroundColor"));
            await page.Context.CloseAsync();
        }
        finally
        {
            await panel.RemoveServerAsync("Silent");
        }
    }
}
