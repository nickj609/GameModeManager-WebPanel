using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// A weapon's page on Skins: Save waits until a skin is picked, and is the only button in the accent there
[Collection(PanelCollection.Name)]
public class WeaponPageTests(PanelHost panel)
{
    [Fact]
    public async Task Save_waits_for_a_skin()
    {
        await SkinsAsync(true);
        try
        {
            IPage page = await panel.OpenAsync(PanelHost.Player);
            await page.GotoAsync("/skins?weapon=9&team=t", new() { WaitUntil = WaitUntilState.NetworkIdle });
            await Expect(page.Locator(".crumbs .crumb-back .ic")).ToBeVisibleAsync();   // Back to All weapons, as the other pages' back links
            ILocator save = page.Locator(".skin-bar .primary");
            Assert.True(await save.IsDisabledAsync());
            Assert.Equal(1, await page.EvaluateAsync<int>("() => [...document.querySelectorAll('.skin-form :is(button, input:checked + span)')].filter(b => getComputedStyle(b).backgroundColor === getComputedStyle(document.querySelector('.skin-bar .primary')).backgroundColor).length"));

            await page.Locator(".skin-grid label.skin").First.ClickAsync();
            Assert.False(await save.IsDisabledAsync());

            // Worn, there's Remove too. Enter in a field saves; it removed the skin when Remove came first
            ILocator remove = page.Locator(".skin-bar button[name=remove]");
            await save.ClickAsync();
            await Expect(page.Locator("#toasts")).ToContainTextAsync("Saved.");
            await WornAsync();
            Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('.skin-bar .primary').getBoundingClientRect().left > document.querySelector('.skin-bar [name=remove]').getBoundingClientRect().left"));
            await page.Locator(".skin-form input[name=seed]").FillAsync("321");
            IRequest sent = await page.RunAndWaitForRequestAsync(() => page.Locator(".skin-form input[name=seed]").PressAsync("Enter"), request => request.Method == "POST");
            Assert.Contains("seed=321", sent.PostData);
            Assert.DoesNotContain("remove=", sent.PostData);
            await Expect(page.Locator("#toasts")).ToContainTextAsync("Saved.");
            await WornAsync();
            await remove.ClickAsync();
            await Expect(page.Locator("#toasts")).ToContainTextAsync("Saved.");
            await page.Context.CloseAsync();

            // Each stand-in server keeps its own picks, where real ones share a database: opened again until the one that has it answers
            async Task WornAsync()
            {
                for (int tries = 0; tries < 20 && await remove.CountAsync() == 0; tries++)
                    await page.GotoAsync("/skins?weapon=9&team=t", new() { WaitUntil = WaitUntilState.NetworkIdle });
                await Expect(remove).ToBeVisibleAsync();
            }
        }
        finally { await SkinsAsync(false); }
    }

    // Off for the other tests, whose header has no Skins; a running panel picks the file's change up
    private async Task SkinsAsync(bool on)
    {
        string settings = Path.Combine(panel.DataDirectory, "panel.json");
        JsonNode stored = JsonNode.Parse(await File.ReadAllTextAsync(settings))!;
        ((JsonObject)stored["integrations"]!)["feature:skins"] = on;
        await File.WriteAllTextAsync(settings, stored.ToJsonString());
        IPage page = await panel.OpenAsync(PanelHost.Player);
        for (int tries = 0; tries < 40 && (await page.GotoAsync("/skins"))?.Ok != on; tries++)
            await Task.Delay(500);
        await page.Context.CloseAsync();
    }
}
