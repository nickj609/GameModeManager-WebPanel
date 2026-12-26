using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// A backup bigger than the panel takes: said as it's picked, before anything is sent, and as a page to read when it's sent
// anyway. With a real browser, which shows its own error when it's answered while it still sends
[Collection(PanelCollection.Name)]
public class RestoreLimitTests(PanelHost panel)
{
    [Fact]
    public async Task ABackupOverTheLimitIsRefusedInWords()
    {
        string file = Path.Combine(Path.GetTempPath(), $"gmmpanel-big-{Guid.NewGuid():N}.zip");
        using (FileStream big = File.Create(file))
            big.SetLength(301L * 1024 * 1024);
        try
        {
            IPage page = await panel.OpenAsync();
            await page.GotoAsync("/site#backup", new() { WaitUntil = WaitUntilState.NetworkIdle });
            ILocator picker = page.Locator(".restore-form input[type=file]"), restore = page.Locator(".restore-form button");

            await picker.SetInputFilesAsync(file);
            Assert.Contains("300 MB", await picker.EvaluateAsync<string>("box => box.validationMessage"));
            await restore.ClickAsync();
            await Assertions.Expect(page.Locator("#dlg")).ToBeHiddenAsync();   // Not even asked: the form isn't sent

            // Without that check, as when the script didn't load
            await picker.EvaluateAsync("box => box.setCustomValidity('')");
            await restore.ClickAsync();
            await page.Locator("#dlg-actions button").Last.ClickAsync();
            await Assertions.Expect(page.Locator(".error-code")).ToHaveTextAsync("413", new() { Timeout = 60000 });
            Assert.Contains("300 MB", await page.Locator(".page-title").InnerTextAsync());
        }
        finally
        {
            File.Delete(file);
        }
    }
}
