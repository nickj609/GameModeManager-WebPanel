using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// The Admin sidebar on a laptop: the overview first, everything inside it without a scroll bar (fitFolds, panel.js,
// folds the groups that don't fit), the open page's link lit and in view; and every staff page's title in the same place
// and size, a server's Overview as Maps or Bans (staff.css, "One staff shell").
[Collection(PanelCollection.Name)]
public class SidebarTests(PanelHost panel)
{
    private static readonly string[] Pages = ["/overview", "/servers/Production#overview", "/servers/Production#maps",
        "/moderate#bans", "/moderate#seen", "/tasks"];

    [Theory]
    [InlineData(1366, 768)]
    [InlineData(1440, 900)]
    public async Task Sidebar_fits_with_the_open_page_lit(int width, int height)
    {
        var problems = new List<string>();
        var titles = new List<(string Page, string Title)>();
        IPage page = await panel.OpenAsync(size: new ViewportSize { Width = width, Height = height });
        var watch = new PageWatch(page, panel.BaseUrl);
        foreach (string path in Pages)
        {
            await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
            string[] found = await page.EvaluateAsync<string[]>(Sidebar);
            problems.AddRange(found.Select(problem => $"{path}: {problem}"));
            titles.Add((path, await page.EvaluateAsync<string>(Title)));
        }
        string first = titles[0].Title;
        problems.AddRange(titles.Where(t => t.Title != first).Select(t => $"{t.Page}: its title is at {t.Title}, the dashboard's at {first}"));

        string name = $"Sidebar {width}px";
        if (problems.Count > 0)
            await PageWatch.FailAsync(page, name, problems);
        await watch.AssertCleanAsync(name);
        await page.Context.CloseAsync();
    }

    // The server at the top as it is now on every staff page, not only on its own
    [Theory]
    [InlineData("/tasks")]
    [InlineData("/moderate#live")]
    [InlineData("/overview")]
    public async Task The_sidebars_server_is_kept_up_to_date(string address)
    {
        IPage page = await panel.OpenAsync();
        var watch = new PageWatch(page, panel.BaseUrl);
        await page.GotoAsync(address, new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.EvaluateAsync("() => document.querySelectorAll('#staff-side .side-server, #staff-side .side-counts').forEach(line => line.textContent = 'Old')");

        await Assertions.Expect(page.Locator("#staff-side .side-now .switcher-name")).ToHaveTextAsync("Production", new() { Timeout = 15000 });
        await Assertions.Expect(page.Locator("#staff-side .side-counts b").First).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^\d+/\d+$"));
        await watch.AssertCleanAsync("Sidebar refresh");
        await page.Context.CloseAsync();
    }

    // A long map name is cut short, never the number of players beside it
    [Fact]
    public async Task The_sidebars_player_count_is_whole()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/tasks", new() { WaitUntil = WaitUntilState.NetworkIdle });

        bool whole = await page.EvaluateAsync<bool>("""
            () => {
              const count = document.querySelector('#staff-side .side-count'), map = count.previousElementSibling;
              map.textContent = 'A workshop map with a very long name of its own';
              return count.scrollWidth <= count.clientWidth + 1 && count.getBoundingClientRect().right <= count.parentElement.getBoundingClientRect().right + 0.5;
            }
            """);

        Assert.True(whole);
        await page.Context.CloseAsync();
    }

    // No scroll bar, the overview first, one link lit and wholly inside the sidebar
    private const string Sidebar = """
        () => {
          const found = [];
          const side = document.getElementById('staff-side');
          if (!side || !side.clientHeight) return ['no sidebar'];
          if (side.scrollHeight > side.clientHeight + 1) found.push(`the sidebar scrolls (${side.scrollHeight}px in ${side.clientHeight}px)`);
          const first = side.querySelector('.staff-links .side-link');
          if (!first || first.dataset.section !== 'overview') found.push('Overview is not the first link');
          const lit = [...side.querySelectorAll('.side-link.on')].filter(link => link.getBoundingClientRect().height > 0);
          if (lit.length !== 1) found.push(`${lit.length} links lit, not 1`);
          else {
            const room = side.getBoundingClientRect(), at = lit[0].getBoundingClientRect();
            if (at.top < room.top - 0.5 || at.bottom > room.bottom + 0.5) found.push(`"${lit[0].innerText.trim()}" is out of view`);
          }
          return found;
        }
        """;

    // The page's own title: where it starts and its size
    private const string Title = """
        () => {
          const title = [...document.querySelectorAll('main h1')].find(h => h.getBoundingClientRect().height > 0);
          if (!title) return 'none';
          const box = title.getBoundingClientRect();
          return `${Math.round(box.left)},${Math.round(box.top + scrollY)} ${getComputedStyle(title).fontSize}`;
        }
        """;
}
