using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// The Admin sidebar on a laptop: Appeals & reports first, everything inside it without a scroll bar (fitFolds, panel.js,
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

    // No scroll bar, the inbox first, one link lit and wholly inside the sidebar
    private const string Sidebar = """
        () => {
          const found = [];
          const side = document.getElementById('staff-side');
          if (!side || !side.clientHeight) return ['no sidebar'];
          if (side.scrollHeight > side.clientHeight + 1) found.push(`the sidebar scrolls (${side.scrollHeight}px in ${side.clientHeight}px)`);
          const first = side.querySelector('.staff-links .side-link');
          if (!first || !first.classList.contains('inbox')) found.push('Appeals & reports is not the first link');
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
