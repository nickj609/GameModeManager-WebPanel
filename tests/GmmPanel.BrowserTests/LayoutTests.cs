using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// The owner's layout rules, measured in the browser: the header fits on a laptop in the languages with the longest words
// (German, Russian), nothing in it overlapping, cut off or sticking out, and its gaps on the 4px grid; and a server page's
// cards 16px apart, as the CSS says (site.css, ".sv ~ ...").
[Collection(PanelCollection.Name)]
public class LayoutTests(PanelHost panel)
{
    [Theory]
    [InlineData("de", 1366, 768)]
    [InlineData("de", 1440, 900)]
    [InlineData("ru", 1366, 768)]
    [InlineData("ru", 1440, 900)]
    public async Task Header_fits_and_keeps_to_the_grid(string language, int width, int height)
    {
        // Signed in as the owner: the most in the header (every page, the bell, the account with its role)
        IPage page = await panel.OpenAsync(language: language, size: new ViewportSize { Width = width, Height = height });
        var watch = new PageWatch(page, panel.BaseUrl);
        await page.GotoAsync("/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.Equal(language, await page.Locator("html").GetAttributeAsync("lang"));

        string[] problems = await page.EvaluateAsync<string[]>(Header);

        string name = $"Header {language} {width}px";
        if (problems.Length > 0)
            await PageWatch.FailAsync(page, name, problems);
        await watch.AssertCleanAsync(name);
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Server_page_cards_are_16px_apart()
    {
        IPage page = await panel.OpenAsync(steamId: null);
        var watch = new PageWatch(page, panel.BaseUrl);
        await page.GotoAsync("/server/Production", new() { WaitUntil = WaitUntilState.NetworkIdle });

        string[] problems = await page.EvaluateAsync<string[]>(ServerCards);

        if (problems.Length > 0)
            await PageWatch.FailAsync(page, "Server page cards", problems);
        await watch.AssertCleanAsync("Server page cards");
        await page.Context.CloseAsync();
    }

    // Bans' Mutes & gags has seven columns: signed out on a wide screen (staff.css isn't loaded) each record is still one row,
    // its cells side by side rather than stacked, so every column count a public list can have is in site.css
    [Theory]
    [InlineData("/bans?show=bans")]
    [InlineData("/bans?show=mutes")]
    public async Task Public_list_rows_keep_their_cells_side_by_side(string path)
    {
        IPage page = await panel.OpenAsync(steamId: null, size: new() { Width = 1440, Height = 900 });
        await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });

        // Their middles: the cells are centred in the row
        double[] middles = await page.EvaluateAsync<double[]>("() => [...document.querySelectorAll('.data tbody tr:first-child > td')].map(td => { const box = td.getBoundingClientRect(); return box.top + box.height / 2; })");

        Assert.True(middles.Length > 4, $"{path}: {middles.Length} cells in the first row");
        if (middles.Max() - middles.Min() > 2)
            await PageWatch.FailAsync(page, "Public list " + path, [$"the first row's cells are centred at {string.Join(", ", middles.Select(t => Math.Round(t)))}px, not on one line"]);
        await page.Context.CloseAsync();
    }

    // On a 320px phone a ban's player keeps their whole name ("Dev Player"), even on the banned player's own row, whose
    // Appeal button is in the Details pop-up there; German's "Stumm aufgehoben" takes two lines rather than the name's room
    [Theory]
    [InlineData("/bans?show=bans", "en")]
    [InlineData("/bans?show=mutes", "de")]
    public async Task Ban_lists_keep_the_names_on_phones(string path, string language)
    {
        IPage page = await panel.OpenAsync(PanelHost.Player, language, new() { Width = 320, Height = 800 });
        await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });

        string[] cut = await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('.data tbody .player-name')].filter(n => n.scrollWidth > n.clientWidth + 1).map(n => n.textContent + ' ' + n.clientWidth + '/' + n.scrollWidth + 'px')");

        if (cut.Length > 0)
            await PageWatch.FailAsync(page, "Ban list on a phone " + path, cut.Select(c => "cut: " + c).ToArray());
        if (path.EndsWith("bans"))
        {
            // Their own active ban: no Appeal in the row, one in its pop-up
            Assert.False(await page.Locator(".data td.acts > a.button").First.IsVisibleAsync());
            await page.Locator(".data tbody tr").First.Locator("td:has(.ind)").ClickAsync();
            await page.Locator("#details-dlg[open] #details-acts a.button").WaitForAsync();
        }
        await page.Context.CloseAsync();
    }

    // The header's own items (logo, pages, search, theme, bell, account), left to right: each inside the bar and clear of
    // the next, no page name or account line cut off, the logo and the last item 28px in from the edges, and every gap
    // between two items a multiple of 4px (more than 48px is the free space in the middle). fitHeader (panel.js) may have
    // shortened the pages or moved them to the menu: the steps it took are named with a problem.
    private const string Header = """
        () => {
          const found = [];
          const bar = document.querySelector('.site-top');
          if (!bar) return ['no .site-top'];
          const describe = el => el.tagName.toLowerCase() + [...el.classList].map(c => '.' + c).join('');
          const shown = el => {
            const style = getComputedStyle(el), box = el.getBoundingClientRect();
            return style.display !== 'none' && style.visibility !== 'hidden' && box.width > 0 && box.height > 0;
          };
          const onGrid = px => Math.abs(px - Math.round(px / 4) * 4) <= 0.5;
          const edge = bar.getBoundingClientRect();
          const items = [...bar.children].filter(shown);
          for (const el of items) {
            const box = el.getBoundingClientRect();
            if (box.left < edge.left - 0.5 || box.right > edge.right + 0.5) found.push(`${describe(el)} sticks out of the header`);
            if (box.height > edge.height + 2) found.push(`${describe(el)} is taller than the header`);
          }
          for (let i = 1; i < items.length; i++) {
            const a = items[i - 1].getBoundingClientRect(), b = items[i].getBoundingClientRect();
            const gap = b.left - a.right;
            if (gap < -0.5) found.push(`${describe(items[i])} overlaps ${describe(items[i - 1])} by ${(-gap).toFixed(1)}px`);
            else if (gap <= 48 && !onGrid(gap)) found.push(`${gap.toFixed(1)}px from ${describe(items[i - 1])} to ${describe(items[i])}: not on the 4px grid`);
          }
          if (items.length > 0) {
            const left = items[0].getBoundingClientRect().left - edge.left;
            const right = edge.right - items[items.length - 1].getBoundingClientRect().right;
            if (Math.abs(left - 28) > 0.5) found.push(`the logo is ${left.toFixed(1)}px from the left edge, not 28`);
            if (Math.abs(right - 28) > 0.5) found.push(`${describe(items[items.length - 1])} is ${right.toFixed(1)}px from the right edge, not 28`);
          }
          for (const el of bar.querySelectorAll('.top-nav a, .nav-menu summary, .account-name, .account-role, .sign-in')) {
            if (shown(el) && el.scrollWidth > el.clientWidth + 1)
              found.push(`"${el.innerText.trim()}" (${describe(el)}) is cut off`);
          }
          const nav = bar.querySelector('.top-nav');
          if (nav && shown(nav) && nav.scrollWidth > nav.clientWidth + 1) found.push('the pages are wider than their space');
          if (document.documentElement.scrollWidth > innerWidth + 1)
            found.push(`the page scrolls sideways (${document.documentElement.scrollWidth}px in ${innerWidth}px)`);
          const steps = ['nav-short', 'nav-fold', 'nav-tight', 'nav-drawer'].filter(c => bar.classList.contains(c));
          if (found.length && steps.length) found.push(`fitHeader's steps: ${steps.join(', ')}`);
          return found;
        }
        """;

    // The banner (.sv), who's on with the recent maps, the two graphs and the countries: 16px under each other, the two
    // cards of a row 16px apart, and the banner's tiles 8px apart
    private const string ServerCards = """
        () => {
          const found = [];
          const describe = el => el.tagName.toLowerCase() + [...el.classList].map(c => '.' + c).join('');
          const blocks = ['.sv', '.sv ~ .info-lists:not(.sv-month)', '.sv ~ .info-graphs', '.sv ~ .sv-month', '.sv ~ .countries']
            .map(s => document.querySelector(s)).filter(el => el && el.getBoundingClientRect().height > 0);
          if (blocks.length < 3) found.push(`${blocks.length} of the page's blocks, not 3 to 5`);
          for (let i = 1; i < blocks.length; i++) {
            const gap = blocks[i].getBoundingClientRect().top - blocks[i - 1].getBoundingClientRect().bottom;
            if (Math.abs(gap - 16) > 0.5) found.push(`${describe(blocks[i])} is ${gap.toFixed(1)}px under ${describe(blocks[i - 1])}, not 16`);
          }
          const rows = [['.sv ~ .info-lists:not(.sv-month)', 16], ['.sv ~ .info-graphs', 16], ['.sv ~ .sv-month', 16], ['.sv-tiles', 1]];
          for (const [selector, want] of rows) {
            const row = document.querySelector(selector);
            if (!row) continue;
            const cards = [...row.children].filter(c => c.getBoundingClientRect().width > 0);
            for (let i = 1; i < cards.length; i++) {
              const a = cards[i - 1].getBoundingClientRect(), b = cards[i].getBoundingClientRect();
              if (Math.abs(b.top - a.top) > 0.5) continue;   // The next line of tiles
              const gap = b.left - a.right;
              if (Math.abs(gap - want) > 0.5) found.push(`${gap.toFixed(1)}px between two cards in ${selector}, not ${want}`);
            }
          }
          return found;
        }
        """;
}
