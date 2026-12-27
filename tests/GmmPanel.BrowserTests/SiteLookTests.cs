using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// A new site has no logo picture, so its name is in the header and the banner, and it can be any name; it has few servers, so there's
// little over the carousel; and its own pages hold whatever was pasted in
[Collection(PanelCollection.Name)]
public class SiteLookTests(PanelHost panel)
{
    // The menu button and Sign in stay in reach, and the banner shows the whole name (40 letters is the most Site settings takes)
    [Theory]
    [InlineData("Example.gg")]
    [InlineData("Northern European Counter-Strike Players")]
    [InlineData("northern-europe-counter-strike-server.gg")]
    [InlineData("WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW")]
    public async Task Any_name_fits_the_header_and_the_banner(string name)
    {
        var problems = new List<string>();
        await WithAsync(stored => stored["site"]!["name"] = name, "/", $">{(name.EndsWith(".gg") ? name[..^3] : name)}<", async () =>
        {
            foreach (string? who in new[] { null, PanelHost.Owner })
                foreach (string language in new[] { "en", "de", "ru" })
                {
                    IPage page = await panel.OpenAsync(who, language, new() { Width = 1440, Height = 900 });
                    await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
                    foreach (int width in new[] { 1440, 1024, 768, 412, 390, 360, 320 })
                    {
                        await page.SetViewportSizeAsync(width, 844);
                        await page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))");   // fitHeader's turn
                        foreach (string problem in await page.EvaluateAsync<string[]>(Names, name))
                            problems.Add($"{(who == null ? "signed out" : "signed in")} {language} {width}px: {problem}");
                    }
                    await page.Context.CloseAsync();
                }
        });
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    // As far over the carousel as between any two sections, also in a window much taller than what's there
    [Theory]
    [InlineData(1440, 1400, 40)]
    [InlineData(390, 1400, 32)]
    public async Task Nothing_leaves_a_hole_over_the_carousel(int width, int height, int gap)
    {
        await WithAsync(stored => { stored["site"]!["homeTop"] = false; stored["site"]!["homeNew"] = false; }, "/", "home-band", async () =>
        {
            IPage page = await panel.OpenAsync(null, size: new() { Width = width, Height = height });
            await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
            double[] gaps = await page.EvaluateAsync<double[]>("""
                () => {
                  const band = document.querySelector('.home-band').getBoundingClientRect();
                  return [band.top - document.querySelector('.home-above').lastElementChild.getBoundingClientRect().bottom, document.querySelector('.home-band + *').getBoundingClientRect().top - band.bottom];
                }
                """);
            Assert.All(gaps, px => Assert.Equal(gap, px, 0.5));
            await page.Context.CloseAsync();
        });
    }

    // A short page under the banner ends at the bottom of the window, with nothing to scroll to
    [Theory]
    [InlineData(1440, 900)]
    [InlineData(390, 844)]
    public async Task A_short_page_with_the_banner_doesnt_scroll(int width, int height)
    {
        await WithAsync(stored => (stored["pages"] ??= new JsonObject())["rules"] = new JsonObject { ["banner"] = "site" }, "/rules", "home-banner", async () =>
        {
            IPage page = await panel.OpenAsync(null, size: new() { Width = width, Height = height });
            await page.GotoAsync("/rules", new() { WaitUntil = WaitUntilState.NetworkIdle });
            Assert.Equal(height, await page.EvaluateAsync<int>("() => document.documentElement.scrollHeight"));
            Assert.Equal(height, await page.EvaluateAsync<double>("() => document.querySelector('.site-foot').getBoundingClientRect().bottom"), 0.5);
            await page.Context.CloseAsync();
        });
    }

    // An owner's description may have a link. A link preview shows its words only
    [Fact]
    public async Task A_pages_description_can_have_a_link()
    {
        var about = new JsonObject { ["about"] = "Play fair. [Report a player](/report)" };
        await WithAsync(stored => (stored["pages"] ??= new JsonObject())["rules"] = about, "/rules", "Play fair.", async () =>
        {
            IPage page = await panel.OpenAsync();
            await page.GotoAsync("/rules", new() { WaitUntil = WaitUntilState.NetworkIdle });
            await Expect(page.Locator(".page-title p")).ToHaveTextAsync("Play fair. Report a player");
            await Expect(page.Locator(".page-title p a")).ToHaveAttributeAsync("href", "/report");
            await Expect(page.Locator("meta[name=description]")).ToHaveAttributeAsync("content", "Play fair. Report a player");
            await page.Context.CloseAsync();
        });
    }

    // A Workshop link as people paste it, and a word without a space, break inside their card and their rule
    [Theory]
    [InlineData("/pages/own-long")]
    [InlineData("/rules")]
    public async Task A_long_word_stays_on_the_page(string path)
    {
        const string link = "https://steamcommunity.com/sharedfiles/filedetails/?id=3070284539&searchtext=surf_ski_2_with_a_long_name_and_no_space";
        string word = string.Concat(Enumerable.Repeat("Community", 6));
        await WithAsync(stored =>
        {
            stored["ownPages"] = new JsonArray(new JsonObject { ["id"] = "own-long", ["text"] = $"{link}\n## [star] {word} | {link}\n{link}\n- {link}\n[{word}](/rules)\n## Two\n- {link}" });
            (stored["pages"] ??= new JsonObject())["own-long"] = new JsonObject { ["label"] = "Long", ["title"] = word, ["about"] = link };
            stored["rules"] = $"## {word}\n{link}\n! {link}\n! {word} {link}\nNo **{word}**";
        }, path, "filedetails", async () =>
        {
            foreach (int width in new[] { 1440, 390, 320 })
            {
                IPage page = await panel.OpenAsync(null, size: new() { Width = width, Height = 844 });
                await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
                string[] problems = await page.EvaluateAsync<string[]>("""
                    () => {
                      const found = [], box = document.querySelector('.frame-body'), style = getComputedStyle(box), right = box.getBoundingClientRect().right - parseFloat(style.paddingRight);
                      for (const el of box.querySelectorAll('*')) if (el.getBoundingClientRect().right > right + 0.5) found.push(`${el.tagName} ${el.className} ends at ${el.getBoundingClientRect().right}, not ${right}: ${el.textContent.trim().slice(0, 40)}`);
                      for (const a of box.querySelectorAll('a:not([class])')) if (!getComputedStyle(a).textDecorationLine.includes('underline')) found.push(`not underlined in ${a.parentElement.tagName}`);
                      if (box.querySelectorAll('a:not([class])').length < 3) found.push('no links to look at');
                      return found;
                    }
                    """);
                if (problems.Length > 0)
                    await PageWatch.FailAsync(page, $"Long words {path} {width}px", problems);
                await page.Context.CloseAsync();
            }
        });
    }

    // The featured server on a phone, over the brightest map there can be: each line of words is 4.5:1 to what is behind its letters
    [Theory]
    [InlineData(ColorScheme.Dark)]
    [InlineData(ColorScheme.Light)]
    public async Task The_featured_server_reads_over_a_white_map(ColorScheme theme)
    {
        IPage page = await panel.OpenAsync(null, size: new() { Width = 390, Height = 844 });
        await page.EmulateMediaAsync(new() { ColorScheme = theme, ReducedMotion = ReducedMotion.Reduce });
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.Equal(theme.ToString().ToLowerInvariant(), await page.Locator("html").GetAttributeAsync("data-theme"));
        await page.EvaluateAsync("""
            async () => {
              const card = document.querySelector('.featured'), white = document.createElement('canvas');
              card.classList.remove('plain');
              card.querySelector(':scope > img')?.remove();
              [white.width, white.height] = [16, 9];
              const pen = white.getContext('2d');
              pen.fillStyle = '#fff';
              pen.fillRect(0, 0, 16, 9);
              const map = Object.assign(new Image(), { src: white.toDataURL() });
              await map.decode();
              card.prepend(map);
            }
            """);
        foreach (string off in new[] { "", "off" })
        {
            await page.EvaluateAsync("off => document.querySelector('.featured-who > small').className = off", off);
            foreach (string line in new[] { ".featured-who > small", ".featured-name", ".featured-who > .meta" })
            {
                ILocator words = page.Locator(line);
                string color = await words.EvaluateAsync<string>("el => getComputedStyle(el).color");
                string shown = Convert.ToBase64String(await words.ScreenshotAsync());
                await words.EvaluateAsync("el => el.style.color = 'transparent'");   // Only the letters go: their shadow stays
                string behind = Convert.ToBase64String(await words.ScreenshotAsync());
                await words.EvaluateAsync("el => el.style.color = ''");
                double ratio = await page.EvaluateAsync<double>(Contrast, new[] { shown, behind, color });
                Assert.True(ratio >= 4.5, $"{line} {off}: {ratio:0.00} to 1");
            }
        }
        await page.Context.CloseAsync();
    }

    // The letters are where the two pictures differ most; behind them, the lightest tenth is left out as the edge of the shadow
    private const string Contrast = """
        async ([shown, behind, color]) => {
          async function read(data) {
            const picture = Object.assign(new Image(), { src: 'data:image/png;base64,' + data });
            await picture.decode();
            const canvas = Object.assign(document.createElement('canvas'), { width: picture.width, height: picture.height }), pen = canvas.getContext('2d');
            pen.drawImage(picture, 0, 0);
            return pen.getImageData(0, 0, picture.width, picture.height).data;
          }
          const light = rgb => { const [r, g, b] = rgb.map(c => (c /= 255) <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4); return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
          const a = await read(shown), b = await read(behind), words = light(color.match(/[\d.]+/g).slice(0, 3).map(Number)), under = [];
          for (let i = 0; i < a.length; i += 4) {
            const now = light([a[i], a[i + 1], a[i + 2]]), then = light([b[i], b[i + 1], b[i + 2]]);
            if (Math.abs(now - then) > 0.6 * Math.abs(words - then)) under.push(then);
          }
          under.sort((x, y) => x - y);
          if (under.length < 20) return 0;
          const back = under[Math.floor(under.length * 0.9)];
          return (Math.max(words, back) + 0.05) / (Math.min(words, back) + 0.05);
        }
        """;

    private const string Names = """
        name => {
          const found = [], bar = document.querySelector('.site-top');
          const shown = el => el.getClientRects().length > 0 && el.getBoundingClientRect().width > 0;
          const items = [...bar.children].filter(shown).map(el => [el.className, el.getBoundingClientRect()]);
          items.forEach(([what, box], i) => {
            if (box.left < 0 || box.right > innerWidth) found.push(`${what} from ${box.left} to ${box.right}`);
            // The theme's and the bell's 40px to press share 4px on a phone
            if (i > 0 && box.left < items[i - 1][1].right - (what === 'bell-slot' ? 4.5 : 0.5)) found.push(`${what} overlaps ${items[i - 1][0]}`);
          });
          // What a finger lands on, not only where it is
          for (const button of bar.querySelectorAll('.menu-button, .sign-in')) {
            if (!shown(button)) { if (button.matches('.sign-in') || innerWidth <= 1040) found.push(`no ${button.className}`); continue; }
            const box = button.getBoundingClientRect(), hit = document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2);
            if (!button.contains(hit)) found.push(`${button.className} is under something`);
          }
          if (bar.querySelector('.logo-name').getBoundingClientRect().width < 60) found.push('hardly any of the name in the header');
          if (document.documentElement.scrollWidth > innerWidth) found.push('the page scrolls sideways');

          const banner = document.querySelector('.home-banner').getBoundingClientRect(), text = document.querySelector('.hb-name');
          if (text.textContent !== name) found.push(`the banner says "${text.textContent}"`);
          const range = document.createRange();
          range.selectNodeContents(text);
          const box = range.getBoundingClientRect(), over = text.getBoundingClientRect(), under = document.querySelector('.hb-tagline').getBoundingClientRect();
          if (box.left < 8 || box.right > innerWidth - 8) found.push(`the banner's name from ${box.left} to ${box.right}`);
          if (over.top < banner.top + 4 || under.bottom > banner.bottom - 4) found.push(`the banner's words from ${over.top - banner.top} to ${under.bottom - banner.top} of ${banner.height}`);
          return found;
        }
        """;

    // Site settings changed as the owner would in panel.json, which a running panel picks up, for as long as the check takes
    private async Task WithAsync(Action<JsonNode> change, string path, string shown, Func<Task> check)
    {
        string settings = Path.Combine(panel.DataDirectory, "panel.json"), before = await File.ReadAllTextAsync(settings);
        JsonNode stored = JsonNode.Parse(before)!;
        stored["site"] ??= new JsonObject();
        change(stored);
        IPage page = await panel.OpenAsync(null);
        try
        {
            await File.WriteAllTextAsync(settings, stored.ToJsonString());
            await Task.Delay(Reread);
            await page.GotoAsync(path);
            Assert.Contains(shown, await page.ContentAsync());
            await check();
        }
        finally
        {
            await File.WriteAllTextAsync(settings, before);
            await Task.Delay(Reread);
            await page.Context.CloseAsync();
        }
    }

    private static readonly TimeSpan Reread = TimeSpan.FromSeconds(3);   // PanelStore looks at the file every 2
}
