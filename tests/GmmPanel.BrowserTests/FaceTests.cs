using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// Steam's picture host down or blocked: every player's picture becomes the letter tile players without one have
[Collection(PanelCollection.Name)]
public class FaceTests(PanelHost panel)
{
    // Whether Steam knows these players depends on the network the tests run in, so each tile becomes a picture on its way to
    // the browser, and none of them loads
    private static async Task PicturesThatFailAsync(IPage page, string path)
    {
        await page.RouteAsync("https://avatars*/**", route => route.AbortAsync());
        await page.RouteAsync($"**{path}**", async route =>
        {
            IAPIResponse answer = await route.FetchAsync();
            string html = Regex.Replace(await answer.TextAsync(), """<span class="([^"]*?)(?: avatar)? letter tone-(\d)"[^>]*>(.)</span>""",
                "<img class=\"$1\" src=\"https://avatars.steamstatic.com/none$2.jpg\" alt=\"\" data-face=\"$3 tone-$2\" loading=\"lazy\">");
            // The viewer's own, in the header
            html = html.Replace("<span class=\"account-role", "<img class=\"avatar\" id=\"own\" src=\"https://avatars.steamstatic.com/own.jpg\" alt=\"\" data-face=\"D tone-0\"><span class=\"account-role");
            await route.FulfillAsync(new() { Response = answer, Body = html });
        });
    }

    private const string Tiles = "() => [...document.querySelectorAll('main .letter')].map(t => [t.textContent, [...t.classList].sort().join(' '), t.offsetWidth, t.offsetHeight, getComputedStyle(t).backgroundColor, getComputedStyle(t).fontSize].join('|')).join('\\n')";

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(390, 844)]
    public async Task A_picture_that_does_not_load_becomes_the_letter_tile(int width, int height)
    {
        IPage page = await panel.OpenAsync(size: new() { Width = width, Height = height });
        await page.RouteAsync("https://avatars*/**", route => route.AbortAsync());
        await page.GotoAsync("/stats", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(page.Locator("img[data-face]")).ToHaveCountAsync(0);
        string without = await page.EvaluateAsync<string>(Tiles);
        Assert.Contains("pod-face", without);
        Assert.Contains("small", without);

        // They fail before the script is there
        await PicturesThatFailAsync(page, "/stats");
        await page.RouteAsync("**/js/panel.js**", async route => { await Task.Delay(700); await route.ContinueAsync(); });
        await page.GotoAsync("/stats", new() { WaitUntil = WaitUntilState.NetworkIdle });
        for (int y = 0; y < 3000; y += 400)   // Lazy ones load as they come near
            await page.EvaluateAsync($"() => scrollTo(0, {y})");
        await Expect(page.Locator("img[data-face]")).ToHaveCountAsync(0);
        Assert.Equal(without, await page.EvaluateAsync<string>(Tiles));
        if (width > 1000)
            Assert.Equal("34x34 rgb(184, 67, 63)", await page.EvaluateAsync<string>("() => { const own = document.querySelector('.account summary .avatar'); return own.offsetWidth + 'x' + own.offsetHeight + ' ' + getComputedStyle(own).backgroundColor; }"));

        // And in what a search brings later
        await page.EvaluateAsync("() => document.querySelector('main table').dataset.old = '1'");
        await page.Locator("main input[type=search], main input[name=q]").First.FillAsync("Dev");
        await Expect(page.Locator("main table[data-old]")).ToHaveCountAsync(0);
        await Expect(page.Locator("main .player .avatar.letter").First).ToBeVisibleAsync();
        await Expect(page.Locator("img[data-face]")).ToHaveCountAsync(0);
        await page.Context.CloseAsync();
    }

    // The Details pop-up has one picture for every record: lost for one, it's there for the next
    [Fact]
    public async Task Details_has_the_letter_too()
    {
        IPage page = await panel.OpenAsync(steamId: null);
        await page.RouteAsync("https://avatars*/**", route => route.Request.Url.Contains("good")
            ? route.FulfillAsync(new() { ContentType = "image/svg+xml", Body = "<svg xmlns='http://www.w3.org/2000/svg' width='64' height='64'/>" }) : route.AbortAsync());
        await page.GotoAsync("/bans", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator details = page.Locator("[data-details]").First, face = page.Locator("#details-face"), letter = page.Locator("#details-letter");
        foreach (bool loads in new[] { false, true })
        {
            await details.EvaluateAsync("(button, name) => button.dataset.details = JSON.stringify({ ...JSON.parse(button.dataset.details), avatar: 'https://avatars.steamstatic.com/' + name + '.jpg' })", loads ? "good" : "none");
            await details.EvaluateAsync("button => button.click()");
            await Expect(loads ? face : letter).ToBeVisibleAsync();
            await Expect(loads ? letter : face).ToBeHiddenAsync();
            await page.Locator("#details-close").ClickAsync();
        }
        await page.Context.CloseAsync();
    }
}
