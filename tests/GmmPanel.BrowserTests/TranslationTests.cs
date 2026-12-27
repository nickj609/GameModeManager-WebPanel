using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// Polish and Russian have some of the panel's longest words. On Manage, every section is laid out in turn on a desktop and
// a phone, and no button, tab or label may be wider than its own box, cut off by a box around it, or off the screen, and
// the page may not scroll sideways.
[Collection(PanelCollection.Name)]
public class TranslationTests(PanelHost panel)
{
    private static readonly ViewportSize Desktop = new() { Width = 1280, Height = 800 };
    private static readonly ViewportSize Phone = new() { Width = 390, Height = 844 };

    [Theory]
    [InlineData("pl")]
    [InlineData("ru")]
    public async Task Manage_fits_its_translated_labels(string language)
    {
        foreach (ViewportSize size in new[] { Desktop, Phone })
        {
            IPage page = await panel.OpenAsync(language: language, size: size);
            var watch = new PageWatch(page, panel.BaseUrl);
            await page.GotoAsync("/servers/Production", new() { WaitUntil = WaitUntilState.NetworkIdle });
            Assert.Equal(language, await page.Locator("html").GetAttributeAsync("lang"));

            string[] problems = await page.EvaluateAsync<string[]>(Overflow);

            string name = $"Manage {language} {size.Width}px";
            if (problems.Length > 0)
                await PageWatch.FailAsync(page, name, problems);
            await watch.AssertCleanAsync(name);
            await page.Context.CloseAsync();
        }
    }

    // Shows each of Manage's sections in turn (the page's next refresh puts the open one back) and measures every visible
    // button, tab and label, synchronously, so the 5 s refresh can't swap the page in the middle
    private const string Overflow = """
        () => {
          const selector = 'button, a.button, a.tab, .tab, label, .label, th, .group-title, summary, .role-tag';
          const found = new Set();
          const describe = el => el.tagName.toLowerCase() + [...el.classList].map(c => '.' + c).join('');
          const measure = where => {
            for (const el of document.querySelectorAll(selector)) {
              const box = el.getBoundingClientRect();
              if (box.width <= 2 || box.height <= 2) continue;   // Hidden, or only for screen readers
              const text = (el.innerText || el.getAttribute('aria-label') || '').trim().replace(/\s+/g, ' ').slice(0, 60);
              if (!text) continue;
              let why = null, scrolls = false;
              if (getComputedStyle(el).display !== 'inline' && el.scrollWidth > el.clientWidth + 1) why = 'wider than its box';
              for (let up = el.parentElement; !why && up && up !== document.body; up = up.parentElement) {
                const overflow = getComputedStyle(up).overflowX;
                if (overflow === 'visible') continue;
                if (overflow === 'auto' || overflow === 'scroll') { scrolls = true; break; }   // Scrolls on purpose
                const outer = up.getBoundingClientRect();
                if (box.right > outer.right + 1 || box.left < outer.left - 1) why = 'cut off by ' + describe(up);
                break;
              }
              if (!why && !scrolls && (box.right > innerWidth + 1 || box.left < -1)) why = 'off the screen';
              if (why) found.add(`${where}: ${describe(el)} "${text}" ${why}`);
            }
            if (document.documentElement.scrollWidth > innerWidth + 1)
              found.add(`${where}: the page scrolls sideways (${document.documentElement.scrollWidth}px in ${innerWidth}px)`);
          };
          const panes = [...document.querySelectorAll('#server-body .pane')];
          const open = panes.find(p => p.classList.contains('on'));
          for (const pane of panes.length ? panes : [null]) {
            panes.forEach(p => p.classList.toggle('on', p === pane));
            measure(pane ? pane.dataset.pane : 'page');
          }
          panes.forEach(p => p.classList.toggle('on', p === open));
          return [...found];
        }
        """;
}
