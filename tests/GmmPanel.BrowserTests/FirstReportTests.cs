using System.Diagnostics;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// A server that hasn't reported since the panel started has no sections yet, and the sidebar none of its links. Its pages
// stay put until the first report (the bell's answer alone isn't one), which draws the page again, once, with both
[Collection(PanelCollection.Name)]
public class FirstReportTests(PanelHost panel)
{
    [Theory]
    [InlineData("console")]
    [InlineData("plugins")]
    public async Task A_page_waits_for_its_servers_first_report(string section)
    {
        string name = "New-" + section;
        string token = await panel.AddServerAsync(name);
        Process? agent = null;
        try
        {
            IPage page = await panel.OpenAsync();
            // The running panel reads its list again within a few seconds
            for (int i = 0; i < 20 && (await page.APIRequest.GetAsync($"/servers/{name}")).Status == 404; i++)
                await Task.Delay(500);
            var watch = new PageWatch(page, panel.BaseUrl);
            int loads = 0;
            page.DOMContentLoaded += (_, _) => Interlocked.Increment(ref loads);
            await page.GotoAsync($"/servers/{name}/admin#{section}");
            await Expect(page.Locator("#server-body .banner")).ToBeVisibleAsync();

            await Task.Delay(3000);   // Long enough for the bell, whose answer started the reloads

            Assert.Equal(1, loads);

            agent = panel.Connect(name, token, "Casual", "de_dust2", "Example | New", 10);

            // The section the address asked for, with its tab lit
            await Expect(page.Locator($"#server-body .pane[data-pane={section}]")).ToBeVisibleAsync(new() { Timeout = 20_000 });
            await Expect(page.Locator($".page-tabs a.on[data-section={section}]")).ToHaveCountAsync(1);
            await Task.Delay(1000);
            Assert.Equal(2, loads);
            await watch.AssertCleanAsync("First report " + section);
            await page.Context.CloseAsync();
        }
        finally
        {
            await panel.RemoveServerAsync(name, agent);
        }
    }
}
