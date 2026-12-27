using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// What went wrong in a tab while a test used it: console errors (a CSP refusal or a failed load shows there too), uncaught
// script errors, the panel's answers of 400 or more, and its requests that never got an answer
public sealed class PageWatch
{
    private readonly IPage _page;
    private readonly List<string> _problems = new();

    public PageWatch(IPage page, string baseUrl)
    {
        _page = page;
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
                Add($"console: {message.Text} ({message.Location})");
        };
        page.PageError += (_, error) => Add($"script: {error}");
        page.Response += (_, response) =>
        {
            if (response.Status >= 400 && response.Url.StartsWith(baseUrl, StringComparison.Ordinal))
                Add($"{response.Status} {response.Request.Method} {response.Url}");
        };
        // A navigation cancels the polls still running on the page it leaves: that's not a failure
        page.RequestFailed += (_, request) =>
        {
            if (request.Url.StartsWith(baseUrl, StringComparison.Ordinal) && request.Failure != "net::ERR_ABORTED")
                Add($"failed: {request.Method} {request.Url} ({request.Failure})");
        };
    }

    public async Task AssertCleanAsync(string name)
    {
        string[] found;
        lock (_problems)
            found = _problems.ToArray();
        if (found.Length > 0)
            await FailAsync(_page, name, found);
    }

    // A full-page screenshot beside the panel's log (browser-results), then the test fails with every problem listed
    public static async Task FailAsync(IPage page, string name, IReadOnlyCollection<string> problems)
    {
        string file = Path.Combine(PanelHost.Results, string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '-')) + ".png");
        await page.ScreenshotAsync(new() { Path = file, FullPage = true });
        Assert.Fail($"{name}: {problems.Count} problem(s), screenshot {file}\n  " + string.Join("\n  ", problems));
    }

    private void Add(string problem)
    {
        lock (_problems)
            _problems.Add(problem);
    }
}
