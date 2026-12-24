using Microsoft.Playwright;
using Xunit.Abstractions;

namespace GmmPanel.BrowserTests;

// What a first visit costs (an empty cache): the bytes the panel sends as they go over the wire (its files compressed, the
// pages not) and how many requests, until the page goes quiet. A budget catches a page that grows by a lot, like a picture
// or a script added to every page, not a few KB. Other sites' files (Steam avatars) are listed, not counted.
//
// The budgets are what each page weighed plus about 15%, rounded up to 5 KB, and its requests plus 2 (Home loads Barlow
// 700 only on some runs). Measured 2026-12-24 on Windows after the CSS layers and staff.css, the heaviest of five runs: Home 276 KB in 11
// requests, Server page 255 KB in 10, Public profile 264 KB in 11. To set them again after a page changes for good (new files, fonts): run
// these tests a few times, take the heaviest of each (the test prints it, and on GitHub it's in the run's summary), and
// apply the same rule.
[Collection(PanelCollection.Name)]
public class PageWeightTests(PanelHost panel, ITestOutputHelper output)
{
    [Theory]
    [InlineData("Home", "/", 320, 13)]
    [InlineData("Server page", "/server/Production", 295, 12)]
    [InlineData("Public profile", "/u/" + PanelHost.Player, 305, 13)]
    public async Task First_visit_stays_in_its_budget(string name, string path, int kilobytes, int requests)
    {
        IPage page = await panel.OpenAsync(steamId: null);
        var finished = new List<IRequest>();
        page.RequestFinished += (_, request) => { lock (finished) finished.Add(request); };

        await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });

        IRequest[] all;
        lock (finished)
            all = finished.ToArray();
        long bytes = 0;
        int count = 0;
        var lines = new List<string>();
        foreach (IRequest request in all)
        {
            var sizes = await request.SizesAsync();
            long body = Math.Max(0, sizes.ResponseBodySize);
            bool ours = request.Url.StartsWith(panel.BaseUrl, StringComparison.Ordinal);
            if (ours)
            {
                bytes += body;
                count++;
            }
            lines.Add($"{body / 1024.0,8:0.0} KB  {(ours ? request.Url[panel.BaseUrl.Length..] : request.Url + " (not counted)")}");
        }
        string summary = $"{name}: {bytes / 1024.0:0} KB in {count} requests (budget {kilobytes} KB, {requests})";
        output.WriteLine(summary + "\n" + string.Join("\n", lines.OrderByDescending(l => l)));
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } file)
            File.AppendAllText(file, $"- {summary}\n");

        var problems = new List<string>();
        if (bytes > kilobytes * 1024L)
            problems.Add($"{bytes / 1024} KB, over its {kilobytes} KB");
        if (count > requests)
            problems.Add($"{count} requests, over its {requests}");
        if (problems.Count > 0)
            await PageWatch.FailAsync(page, name + " weight", problems.Append(string.Join("\n  ", lines)).ToList());
        await page.Context.CloseAsync();
    }
}
