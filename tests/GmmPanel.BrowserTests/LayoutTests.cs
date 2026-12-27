using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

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
    public async Task Server_page_sections_are_32px_apart()
    {
        IPage page = await panel.OpenAsync(steamId: null);
        var watch = new PageWatch(page, panel.BaseUrl);
        await page.GotoAsync("/server/Production", new() { WaitUntil = WaitUntilState.NetworkIdle });

        string[] problems = await page.EvaluateAsync<string[]>(ServerCards);

        if (problems.Length > 0)
            await PageWatch.FailAsync(page, "Server page sections", problems);
        await watch.AssertCleanAsync("Server page sections");
        await page.Context.CloseAsync();
    }

    // The stat strip of a server's page is never cut: German's "unter einer Minute" (Online for) takes two lines
    [Theory]
    [InlineData(1000)]
    [InlineData(930)]
    [InlineData(390)]
    public async Task Server_stats_are_never_cut(int width)
    {
        IPage page = await panel.OpenAsync(steamId: null, language: "de", size: new() { Width = width, Height = 900 });
        await page.GotoAsync("/server/Production", new() { WaitUntil = WaitUntilState.NetworkIdle });

        string[] cut = await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('#sv-stats b')].filter(b => b.scrollWidth > b.clientWidth + 1).map(b => b.textContent + ' ' + b.clientWidth + '/' + b.scrollWidth + 'px')");

        if (cut.Length > 0)
            await PageWatch.FailAsync(page, $"Server stats {width}px", cut.Select(c => "cut: " + c).ToArray());
        await page.Context.CloseAsync();
    }

    // A mode with settings and nothing else: they look as they do beside a description, not like a single group of commands
    [Fact]
    public async Task A_modes_settings_have_no_lines_between_them()
    {
        IPage page = await panel.OpenAsync(steamId: null, size: new() { Width = 1440, Height = 900 });
        await page.GotoAsync("/modes?mode=Battle%20Ball", new() { WaitUntil = WaitUntilState.NetworkIdle });

        Assert.Equal(1, await page.Locator(".mode-parts > .command-group").CountAsync());
        string[] lines = await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('.mode-parts .mode-facts li')].map(li => getComputedStyle(li)).map(li => li.display + ' ' + li.borderBottomWidth + ' ' + li.paddingBottom)");

        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.Equal("flex 0px 0px", line));
        await page.Context.CloseAsync();
    }

    // Site settings has one title at every width: the page's own beside the section list, the section picker in its place on
    // narrow windows
    [Theory]
    [InlineData(1000)]
    [InlineData(861)]
    [InlineData(860)]
    public async Task Site_settings_always_has_a_title(int width)
    {
        IPage page = await panel.OpenAsync(size: new() { Width = width, Height = 800 });
        await page.GotoAsync("/site", new() { WaitUntil = WaitUntilState.NetworkIdle });

        int shown = await page.EvaluateAsync<int>("() => [...document.querySelectorAll('.frame-body > .page-title, .rail > .rail-pick')].filter(e => e.getBoundingClientRect().width > 1).length");

        Assert.Equal(1, shown);
        await page.Context.CloseAsync();
    }

    // Fields, lists, buttons and link buttons that stand in one row are as tall as each other
    [Theory]
    [InlineData("/audit", ".audit-export :is(input[type=search], select, button, .button)")]
    [InlineData("/site#look", ".theme-file :is(button, .button)")]
    [InlineData("/report", "main form :is(select, input[type=url], button[type=submit])")]
    [InlineData("/moderate#bans", "[data-pane=bans] :is(.mod-tools, .mod-form) :is(input:not([type=hidden]), select, button)")]
    [InlineData("/profile#profile", ".discord-name :is(input[type=text], button)")]
    public async Task Controls_in_a_row_are_as_tall_as_each_other(string path, string controls)
    {
        IPage page = await panel.OpenAsync(size: new() { Width = 1440, Height = 900 });
        await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });

        string[] heights = await page.EvaluateAsync<string[]>("controls => [...document.querySelectorAll(controls)].filter(c => c.offsetWidth).map(c => c.getBoundingClientRect().height + ' ' + (c.name || c.textContent.trim()))", controls);

        Assert.True(heights.Length > 1, "Nothing to measure at " + path);
        Assert.All(heights, height => Assert.StartsWith("36 ", height));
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

    // A long list's header row: clear in its place, so the panel's pattern runs on behind it, and filled while it's pinned
    // under the site's header with rows passing behind it
    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task List_headers_fill_only_while_pinned(int width)
    {
        IPage page = await panel.OpenAsync(steamId: null, size: new() { Width = width, Height = 420 });
        await page.GotoAsync("/bans?show=bans", new() { WaitUntil = WaitUntilState.NetworkIdle });
        const string filled = "() => getComputedStyle(document.querySelector('.data > thead')).backgroundColor !== 'rgba(0, 0, 0, 0)'";

        Assert.False(await page.EvaluateAsync<bool>(filled));

        await page.EvaluateAsync("() => scrollBy(0, document.querySelector('.data > tbody').getBoundingClientRect().top - 40)");
        await page.WaitForFunctionAsync(filled);
        // Under the site's header, not scrolled away with the rows
        Assert.True(await page.EvaluateAsync<bool>("() => Math.abs(document.querySelector('.data > thead').getBoundingClientRect().top - document.querySelector('.site-top').getBoundingClientRect().bottom) < 1.5"));

        await page.EvaluateAsync("() => scrollTo(0, 0)");
        await page.WaitForFunctionAsync("() => !(" + filled + ")()");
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

    // A long server name ends in "..." before the players beside it (the phone's server card) and the row's buttons (Site settings)
    [Theory]
    [InlineData("/servers/Production", ".server-card .ind-name", ".server-card", ".server-count")]
    [InlineData("/site?tab=servers", ".pane[data-pane=servers] .row .ind-name", ".row", ".plugin-acts")]
    public async Task A_long_server_name_leaves_room_for_whats_beside_it(string path, string name, string box, string beside)
    {
        IPage page = await panel.OpenAsync(size: new() { Width = 390, Height = 844 });
        await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });

        double[] at = await page.EvaluateAsync<double[]>("""
            ([name, box, beside]) => {
              const shown = [...document.querySelectorAll(name)].find(n => n.offsetWidth > 0);
              shown.textContent = 'A long community server name, 24/7 and no lag at all';
              return [shown.getBoundingClientRect().right, shown.closest(box).querySelector(beside).getBoundingClientRect().left, shown.getBoundingClientRect().width];
            }
            """, new[] { name, box, beside });
        Assert.InRange(at[0], 1, at[1]);
        Assert.True(at[2] > 100, $"Only {at[2]}px of the name");
        await page.Context.CloseAsync();
    }

    // On a phone a board shows a rank's emblem alone, not its name, so the player's own has the room
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public async Task A_boards_names_have_the_room_on_phones(string language)
    {
        IPage page = await panel.OpenAsync(null, language, new() { Width = 390, Height = 844 });
        await page.GotoAsync("/stats?show=ranks", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator(".data.board tbody .player-name").First.WaitForAsync();

        double[] room = await page.EvaluateAsync<double[]>("""
            () => {
              const names = [...document.querySelectorAll('.data.board tbody .player-name')];
              names.forEach(n => n.textContent = 'A player with a long name');
              return names.map(n => n.getBoundingClientRect().width);
            }
            """);

        Assert.All(room, px => Assert.True(px >= 100, $"Only {px}px for a name"));   // 47px beside "Legendary Eagle"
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

    // The list of servers keeps its columns in place on every mode's tab, whatever is written in them
    [Theory]
    [InlineData(1440)]
    [InlineData(1230)]
    public async Task The_server_lists_columns_stay_put(int width)
    {
        IPage page = await panel.OpenAsync(steamId: null, size: new ViewportSize { Width = width, Height = 900 });
        var places = new List<string>();
        foreach (string mode in new[] { "", "Casual", "Competitive" })
        {
            await page.GotoAsync("/?mode=" + mode);
            await Expect(page.Locator(".servers-table tbody tr")).ToHaveCountAsync(mode == "" ? 2 : 1);
            places.Add(await page.EvaluateAsync<string>("() => [...document.querySelectorAll('.servers-table th')].map(th => Math.round(th.getBoundingClientRect().left)).join(' ')"));
        }
        Assert.Single(places.Distinct());
        await page.Context.CloseAsync();
    }

    // The header (.sv), Players, the band (who's on, top players, recent maps) and the countries: 32px under each other,
    // the band's three lists 40px apart side by side, and the header's tiles 1px apart
    private const string ServerCards = """
        () => {
          const found = [];
          const describe = el => el.tagName.toLowerCase() + [...el.classList].map(c => '.' + c).join('');
          const blocks = ['.sv', '.sv ~ .sv-players', '.sv ~ .sv-band', '.sv ~ .countries']
            .map(s => document.querySelector(s)).filter(el => el && el.getBoundingClientRect().height > 0);
          if (blocks.length < 3) found.push(`${blocks.length} of the page's blocks, not 3 or 4`);
          for (let i = 1; i < blocks.length; i++) {
            const gap = blocks[i].getBoundingClientRect().top - blocks[i - 1].getBoundingClientRect().bottom;
            if (Math.abs(gap - 32) > 0.5) found.push(`${describe(blocks[i])} is ${gap.toFixed(1)}px under ${describe(blocks[i - 1])}, not 32`);
          }
          const rows = [['.sv-band', 40], ['.sv-tiles', 1]];
          for (const [selector, want] of rows) {
            const row = document.querySelector(selector);
            if (!row) continue;
            const cards = [...row.children].filter(c => c.getBoundingClientRect().width > 0);
            for (let i = 1; i < cards.length; i++) {
              const a = cards[i - 1].getBoundingClientRect(), b = cards[i].getBoundingClientRect();
              if (Math.abs(b.top - a.top) > 0.5) continue;   // The next line of tiles
              const gap = b.left - a.right;
              if (Math.abs(gap - want) > 0.5) found.push(`${gap.toFixed(1)}px between two of ${selector}'s items, not ${want}`);
            }
          }
          return found;
        }
        """;
}
