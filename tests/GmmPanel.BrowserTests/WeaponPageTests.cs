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
            await Expect(remove).ToBeVisibleAsync();
            Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('.skin-bar .primary').getBoundingClientRect().left > document.querySelector('.skin-bar [name=remove]').getBoundingClientRect().left"));
            await page.Locator(".skin-form input[name=seed]").FillAsync("321");
            await page.RunAndWaitForResponseAsync(() => page.Locator(".skin-form input[name=seed]").PressAsync("Enter"), answer => answer.Request.Method == "POST");
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await page.GotoAsync("/skins?weapon=9&team=t", new() { WaitUntil = WaitUntilState.NetworkIdle });
            await Expect(remove).ToBeVisibleAsync();
            await Expect(page.Locator(".skin-form input[name=seed]")).ToHaveValueAsync("321");
            await remove.ClickAsync();
            await Expect(remove).ToHaveCountAsync(0);
            await page.Context.CloseAsync();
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
