using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// Who downloads what. staff.css and staff.js reach only a staff member or a panel admin (here the owner), never a visitor or a
// player. site.css's extra font faces (Barlow's Latin Extended and Vietnamese, Fira Sans for Cyrillic) are fetched only by a
// page that shows those letters, so an English or German page gets the same fonts as before (the footer's language list,
// with Русский and Latviešu in it, doesn't fetch them either).
[Collection(PanelCollection.Name)]
public class AssetTests(PanelHost panel)
{
    [Theory]
    [InlineData(null, "/", false)]
    [InlineData(null, "/server/Production", false)]
    [InlineData(PanelHost.Player, "/profile", false)]
    [InlineData(PanelHost.Player, "/", false)]
    [InlineData(PanelHost.Owner, "/servers/Production", true)]
    [InlineData(PanelHost.Owner, "/", true)]
    public async Task Staff_files_only_for_staff(string? steamId, string path, bool staff)
    {
        IPage page = await panel.OpenAsync(steamId);
        List<string> urls = Watch(page);
        await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
        string[] seen = Seen(urls);
        Assert.Equal(staff, seen.Any(url => url.Contains("/css/staff.css")));
        Assert.Equal(staff, seen.Any(url => url.Contains("/js/staff.js")));
        await page.Context.CloseAsync();
    }

    [Theory]
    [InlineData("en", false)]
    [InlineData("de", false)]
    [InlineData("ru", true)]
    [InlineData("uk", true)]
    public async Task Extra_fonts_only_where_their_letters_show(string language, bool cyrillic)
    {
        IPage page = await panel.OpenAsync(steamId: null, language: language);
        List<string> urls = Watch(page);
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => document.fonts.ready");
        string[] fonts = Seen(urls).Where(url => url.Contains("/fonts/")).ToArray();
        Assert.Contains(fonts, url => url.Contains("/fonts/barlow-"));
        Assert.Equal(cyrillic, fonts.Any(url => url.Contains("/fonts/fira-sans-")));
        if (!cyrillic)
            Assert.DoesNotContain(fonts, url => url.Contains("-latin-ext.") || url.Contains("-vietnamese."));
        await page.Context.CloseAsync();
    }

    private static List<string> Watch(IPage page)
    {
        var urls = new List<string>();
        page.Request += (_, request) => { lock (urls) urls.Add(request.Url); };
        return urls;
    }

    private static string[] Seen(List<string> urls)
    {
        lock (urls)
            return urls.ToArray();
    }
}
