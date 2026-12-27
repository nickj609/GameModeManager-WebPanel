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
            // The panel reads its settings again every few seconds, and knows the new server from then on
            for (int i = 0; i < 20; i++)
            {
                await page.GotoAsync("/tasks", new() { WaitUntil = WaitUntilState.NetworkIdle });
                if (await page.Locator("[name=servers][value=Silent]").CountAsync() > 0)
                    break;
                await page.WaitForTimeoutAsync(500);
            }
            string caution = await page.EvaluateAsync<string>("() => { const probe = document.createElement('i'); document.body.append(probe); probe.className = 'probe'; probe.style.color = 'var(--caution)'; const color = getComputedStyle(probe).color; probe.remove(); return color; }");
            await page.EvaluateAsync($"() => {{ htmx.ajax('POST', '/tasks?handler=Run', {{ swap: 'none', values: {{ kind: 'restart', servers: ['{PanelHost.Servers[0].Name}', 'Silent'] }} }}); }}");

            ILocator toast = page.Locator("#toasts .toast");
            await Expect(toast).ToContainTextAsync("Done on 1 of 2 servers.");
            Assert.Contains(caution, await toast.EvaluateAsync<string>("toast => getComputedStyle(toast, '::before').backgroundImage"));   // The bar at its start
            await Expect(toast.Locator(".toast-ic svg")).ToHaveCSSAsync("color", caution);
            LocatorBoundingBoxResult icon = (await toast.Locator(".toast-ic svg").BoundingBoxAsync())!;
            Assert.Equal((16, 16), ((int)Math.Round(icon.Width), (int)Math.Round(icon.Height)));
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

    // A state's own colour is a rule beside the plain one's: in an earlier cascade layer it would lose to it, and all would look like an error
    [Fact]
    public async Task Messages_and_notices_have_their_own_colours()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/rules");
        string wrong = await page.EvaluateAsync<string>("""
            () => {
                const box = document.createElement("div"), wrong = [];
                box.className = "bell-list";
                document.querySelector("main").append(box);
                const colour = (html, pick) => { box.innerHTML = html; return getComputedStyle(pick ? box.querySelector(pick) : box.firstElementChild); };
                const token = name => { box.innerHTML = "<i></i>"; box.firstElementChild.style.color = `var(${name})`; return getComputedStyle(box.firstElementChild).color; };
                for (const theme of ["dark", "light"]) {
                    document.documentElement.dataset.theme = theme;
                    for (const [box, name] of [["banner", "--bad"], ["banner ok", "--ok"], ["banner warn", "--caution"], ["notice ok", "--ok"], ["notice bad", "--bad"], ["notice warn", "--warn-text"]]) {
                        const is = colour(`<div class="${box}"><svg class="ic"></svg></div>`, ".ic").color, wanted = token(name);
                        if (is !== wanted) wrong.push(`${theme} ${box}: ${is}, not ${wanted}`);
                    }
                    const backs = ["banner", "banner ok", "banner warn"].map(b => colour(`<div class="${b}"></div>`).backgroundColor);
                    if (new Set(backs).size !== 3) wrong.push(`${theme} banners: ${backs}`);
                }
                // Last seen, on a player's page and a ticket: quieter than Online
                const weight = state => colour(`<div class="profile-facts"><span class="ind ${state}"></span></div>`, ".ind").fontWeight;
                if (weight("off") !== "400" || weight("ok") !== "600") wrong.push(`Last seen ${weight("off")}, Online ${weight("ok")}`);
                box.remove();
                return wrong.join("\n");
            }
            """);
        Assert.Equal("", wrong);
        await page.Context.CloseAsync();
    }
}
