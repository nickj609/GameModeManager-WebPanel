using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// The Servers page's carousel: its slides take turns every 8 seconds until someone turns them, and then only by hand
[Collection(PanelCollection.Name)]
public class CarouselTests(PanelHost panel)
{
    private const int Turn = 8000;

    // The page on a clock of the test's own, with the carousel in view and the mouse away from it
    private async Task<IPage> CarouselAsync(ReducedMotion motion = ReducedMotion.NoPreference)
    {
        IPage page = await panel.OpenAsync(steamId: null);
        await page.EmulateMediaAsync(new() { ReducedMotion = motion });
        await page.Clock.InstallAsync();
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator(".home-band").ScrollIntoViewIfNeededAsync();
        await Expect(page.Locator(".band-arrow").First).ToBeVisibleAsync();
        Assert.True(await page.Locator(".band-slide").CountAsync() >= 2);
        await page.EvaluateAsync("() => new Promise(done => new IntersectionObserver((_, own) => { own.disconnect(); done(); }).observe(document.querySelector('.home-band')))");   // As the carousel's own has by then
        return page;
    }

    // Which slide is on, and that it's the only one
    private static async Task<int> OnAsync(IPage page) =>
        Assert.Single(await page.EvaluateAsync<int[]>("() => [...document.querySelectorAll('.band-slide')].flatMap((slide, i) => slide.classList.contains('on') ? [i] : [])"));

    private static async Task<int> AfterAsync(IPage page, int turns)
    {
        await page.Clock.RunForAsync(turns * Turn);
        return await OnAsync(page);
    }

    // Looked at after each turn there would have been: all of them together could end where they began
    private static async Task StaysAsync(IPage page, int slide)
    {
        for (int turn = 0; turn < 3; turn++)
            Assert.Equal(slide, await AfterAsync(page, 1));
    }

    [Fact]
    public async Task The_slides_take_turns_but_not_under_the_mouse()
    {
        IPage page = await CarouselAsync();
        int slides = await page.Locator(".band-slide").CountAsync();
        Assert.Equal(0, await OnAsync(page));
        Assert.Equal(1, await AfterAsync(page, 1));
        Assert.Equal(0, await AfterAsync(page, slides - 1));   // Around again

        await page.Locator(".home-band").HoverAsync();
        await StaysAsync(page, 0);
        await page.Mouse.MoveAsync(0, 0);
        Assert.Equal(1, await AfterAsync(page, 1));
        await page.Context.CloseAsync();
    }

    // Once someone turns them by hand, or is on them with the keyboard, they stay for as long as the page is open
    [Theory]
    [InlineData("arrow")]
    [InlineData("back")]
    [InlineData("key")]
    [InlineData("tab")]
    [InlineData("swipe")]
    public async Task They_stop_for_good_once_someone_uses_them(string by)
    {
        IPage page = await CarouselAsync();
        int last = await page.Locator(".band-slide").CountAsync() - 1;
        ILocator back = page.Locator(".band-arrow").First, next = page.Locator(".band-arrow").Last;
        int expected = 1;
        switch (by)
        {
            case "arrow": await next.ClickAsync(); break;
            case "back": await back.ClickAsync(); expected = last; break;
            case "key": await next.FocusAsync(); await page.Keyboard.PressAsync("Enter"); break;
            case "tab": await next.FocusAsync(); expected = 0; break;
            case "swipe":
                await page.EvaluateAsync("""
                    () => {
                        const box = document.querySelector(".home-band"), finger = x => new Touch({ identifier: 1, target: box, clientX: x, clientY: 100 });
                        box.dispatchEvent(new TouchEvent("touchstart", { touches: [finger(300)], changedTouches: [finger(300)] }));
                        box.dispatchEvent(new TouchEvent("touchend", { touches: [], changedTouches: [finger(180)] }));
                    }
                    """);
                break;
        }
        Assert.Equal(expected, await OnAsync(page));

        // Away from it again
        await page.Mouse.MoveAsync(0, 0);
        await page.EvaluateAsync("() => document.activeElement.blur()");
        await StaysAsync(page, expected);

        await next.ClickAsync();   // By hand they still turn
        Assert.Equal((expected + 1) % (last + 1), await OnAsync(page));
        await page.Context.CloseAsync();
    }

    // A device that asks for less motion: only by hand from the start
    [Fact]
    public async Task They_never_turn_by_themselves_without_motion()
    {
        IPage page = await CarouselAsync(ReducedMotion.Reduce);
        await StaysAsync(page, 0);
        await page.Locator(".band-arrow").Last.ClickAsync();
        Assert.Equal(1, await OnAsync(page));
        await page.Context.CloseAsync();
    }

    // The bars of a mission's level that are lit stand out more than the ones that aren't, with a pale and a dark accent, on
    // the panel's own background and on a picture (dark in both themes)
    [Fact]
    public async Task A_missions_level_reads_the_right_way_round()
    {
        IPage page = await panel.OpenAsync(steamId: null);
        try
        {
            foreach (string accent in new[] { "#f4d58d", "#7a1f1f" })
            {
                await SetAccentAsync(page, accent);
                await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
                string wrong = await page.EvaluateAsync<string>("""
                    () => {
                        const band = document.querySelector(".home-band"), pen = document.createElement("canvas").getContext("2d"), wrong = [];
                        // What's seen of a colour over another, as how bright it is
                        const over = (back, colour) => {
                            for (const one of [back, colour]) { pen.fillStyle = one; pen.fillRect(0, 0, 1, 1); }
                            const [r, g, b] = [...pen.getImageData(0, 0, 1, 1).data].map(c => (c /= 255) <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
                            return 0.2126 * r + 0.7152 * g + 0.0722 * b;
                        };
                        const contrast = (a, b) => (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
                        for (const theme of ["dark", "light"])
                            for (const picture of [false, true]) {
                                document.documentElement.dataset.theme = theme;
                                band.classList.toggle("pic", picture);
                                const back = picture ? "#303030" : getComputedStyle(band.querySelector(".home-band-back")).backgroundColor;
                                const [on, off] = [".pips .on", ".pips i:not(.on)"].map(one => contrast(over(back, getComputedStyle(band.querySelector(one)).backgroundColor), over(back, back)));
                                if (on < 2 || on < off * 1.2) wrong.push(`${theme}${picture ? ", a picture" : ""}: lit ${on.toFixed(1)}, not lit ${off.toFixed(1)}`);
                            }
                        return wrong.join("\n");
                    }
                    """);
                Assert.Equal("", wrong);
            }
        }
        finally
        {
            await SetAccentAsync(page, "");
            await page.Context.CloseAsync();
        }
    }

    // Site settings' accent; a running panel picks the file's change up
    private async Task SetAccentAsync(IPage page, string accent)
    {
        string settings = Path.Combine(panel.DataDirectory, "panel.json");
        JsonNode stored = JsonNode.Parse(await File.ReadAllTextAsync(settings))!;
        (stored["site"] ??= new JsonObject())["accent"] = accent;
        await File.WriteAllTextAsync(settings, stored.ToJsonString());
        for (int tries = 0; tries < 40; tries++)
        {
            string css = await (await page.APIRequest.GetAsync(panel.BaseUrl + "/theme.css")).TextAsync();
            if (accent.Length > 0 ? css.Contains("--accent: " + accent) : !css.Contains("--accent: #"))
                return;
            await Task.Delay(500);
        }
        Assert.Fail("The panel didn't take the accent " + accent);
    }

    // The game modes fill their rows whatever their number, none alone in one, on a wide screen and on a phone
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task The_modes_fill_their_rows(int width)
    {
        IPage page = await panel.OpenAsync(steamId: null, size: new() { Width = width, Height = 900 });
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        string wrong = await page.EvaluateAsync<string>("""
            () => {
                const list = document.querySelector(".mode-cards"), one = list.firstElementChild, wrong = [];
                for (let count = 2; count <= 12; count++) {
                    list.replaceChildren(...Array.from({ length: count }, () => one.cloneNode(true)));
                    const box = list.getBoundingClientRect(), rows = new Map();
                    for (const tile of [...list.children].map(li => li.getBoundingClientRect())) rows.set(Math.round(tile.top), [...rows.get(Math.round(tile.top)) ?? [], tile]);
                    for (const row of rows.values())
                        if (Math.abs(row[0].left - box.left) > 1 || Math.abs(row.at(-1).right - box.right) > 1 || row.length < 2 && innerWidth > 960) wrong.push(`${count} modes: a row of ${row.length}, ${row[0].left} to ${row.at(-1).right}`);
                }
                return wrong.join("\n");
            }
            """);
        Assert.Equal("", wrong);
        await page.Context.CloseAsync();
    }
}
