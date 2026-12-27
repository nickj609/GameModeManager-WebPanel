using System.Text;
using System.Text.Json;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace GmmPanel.BrowserTests;

// Deque's axe on every public page and the main signed-in ones, in the light and the dark theme, on a laptop and a phone:
// the WCAG 2.2 A and AA rules. A serious or critical violation fails the page; the rest is printed, and every page's
// findings (with what axe couldn't decide, like contrast over a picture) are kept in browser-results/axe/<page>.txt, which
// CI uploads.
[Collection(PanelCollection.Name)]
public class AccessibilityTests(PanelHost panel, ITestOutputHelper output)
{
    private static readonly ViewportSize Desktop = new() { Width = 1280, Height = 800 };
    private static readonly ViewportSize Phone = new() { Width = 390, Height = 844 };

    private static readonly (ColorScheme Theme, ViewportSize Size)[] Looks =
        [(ColorScheme.Dark, Desktop), (ColorScheme.Light, Desktop), (ColorScheme.Dark, Phone), (ColorScheme.Light, Phone)];

    // WCAG 2.0, 2.1 and 2.2 at A and AA (2.2 added AA rules only)
    private static readonly AxeRunOptions Wcag22 = new()
    {
        RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] },
        ResultTypes = [ResultType.Violations, ResultType.Incomplete]
    };

    // Site settings' sections (SiteModel.Sections), each opened by its #link
    private static readonly string[] SiteSections =
        ["look", "pages", "menu", "links", "integrations", "backgrounds", "maps", "admins", "permissions", "servers", "discord", "status", "retention", "backup"];

    [Theory]
    // Signed out
    [InlineData("Home", "/", null)]
    [InlineData("Server page", "/server/Production", null)]
    [InlineData("Public profile", "/u/" + PanelHost.Player, null)]
    [InlineData("Stats", "/stats", null)]
    [InlineData("Bans", "/bans", null)]
    [InlineData("VIP", "/vip", null)]
    [InlineData("Game modes", "/modes", null)]
    [InlineData("One game mode", "/modes?mode=Casual", null)]
    [InlineData("Rules", "/rules", null)]
    [InlineData("Own page", "/pages/own-guide", null)]
    [InlineData("Privacy", "/privacy", null)]
    [InlineData("Sign in", "/signin", null)]
    // A player
    [InlineData("Home (player)", "/", PanelHost.Player)]
    [InlineData("My profile", "/profile", PanelHost.Player)]
    [InlineData("Missions", "/missions", PanelHost.Player)]
    [InlineData("Store", "/store", PanelHost.Player)]
    [InlineData("Report", "/report", PanelHost.Player)]
    // The owner
    [InlineData("Home (owner)", "/", PanelHost.Owner)]
    [InlineData("Overview", "/overview", PanelHost.Owner)]
    [InlineData("Manage", "/servers/Production", PanelHost.Owner)]
    [InlineData("Moderate", "/moderate", PanelHost.Owner)]
    [InlineData("Hall of fame", "/stats?show=fame", PanelHost.Owner)]   // The live month, the owner's own row under its top 3
    [InlineData("Player", "/players/" + PanelHost.Player, PanelHost.Owner)]
    [InlineData("Tasks", "/tasks", PanelHost.Owner)]
    [InlineData("Audit", "/audit", PanelHost.Owner)]
    public async Task Page_has_no_serious_axe_violations(string name, string path, string? signedInAs)
    {
        var findings = new Findings(name, path);
        foreach (var look in Looks)
        {
            IPage page = await OpenAsync(signedInAs, path, look);
            await ScanAsync(page, look, findings);
            await page.Context.CloseAsync();
        }
        await FinishAsync(findings);
    }

    // Every section of Site settings, loaded once per look: each section is switched to by its #link, as the rail does
    [Fact]
    public async Task Site_settings_have_no_serious_axe_violations()
    {
        var findings = SiteSections.Select(s => new Findings("Site settings " + s, "/site#" + s)).ToArray();
        foreach (var look in Looks)
        {
            IPage page = await OpenAsync(PanelHost.Owner, "/site#" + SiteSections[0], look);
            for (int i = 0; i < SiteSections.Length; i++)
            {
                if (i > 0)
                    await page.EvaluateAsync("section => { location.hash = section; }", SiteSections[i]);
                await page.Locator($".pane[data-pane=\"{SiteSections[i]}\"]").WaitForAsync();
                await ScanAsync(page, look, findings[i]);
            }
            await page.Context.CloseAsync();
        }
        await FinishAsync(findings);
    }

    // A ticket: the player sends a report on someone a server has on, then sees it in its pop-up on My profile, and the
    // owner opens its page (the player first: their server comes with them)
    [Fact]
    public async Task Ticket_has_no_serious_axe_violations()
    {
        IPage page = await panel.OpenAsync(PanelHost.Player);
        await page.GotoAsync("/report", new() { WaitUntil = WaitUntilState.NetworkIdle });
        string someone = await page.Locator("#report-player optgroup option").First.GetAttributeAsync("value")
            ?? throw new InvalidOperationException("Nobody on a server to report");
        await page.Locator("#report-player").SelectOptionAsync(someone);
        await page.Locator("#report-reason").SelectOptionAsync("cheating");
        await page.Locator("#report-text").FillAsync("Aimbot all match, every round on B site.");
        await page.Locator("form.ticket-form button[type=submit]").ClickAsync();
        await page.WaitForURLAsync("**/profile**");   // ?tab=tickets, which panel.js takes off the address once the section is open
        string dialog = await page.Locator("button.row-button[data-dlg^='tdlg-']").First.GetAttributeAsync("data-dlg")
            ?? throw new InvalidOperationException("The new report isn't on My profile");
        await page.Context.CloseAsync();

        var mine = new Findings("Ticket (player)", "/profile#tickets");
        var staff = new Findings("Ticket (owner)", "/tickets/" + dialog["tdlg-".Length..]);
        // The same in Moderate's side panel, beside the reports list (wide windows only)
        var side = new Findings("Ticket (side panel)", "/moderate#reports");
        foreach (var look in Looks)
        {
            page = await OpenAsync(PanelHost.Player, mine.Path, look);
            await page.Locator($"button[data-dlg=\"{dialog}\"]").ClickAsync();
            await page.Locator($"dialog#{dialog}[open]").WaitForAsync();
            await ScanAsync(page, look, mine);
            await page.Context.CloseAsync();

            page = await OpenAsync(PanelHost.Owner, staff.Path, look);
            await ScanAsync(page, look, staff);
            await page.Context.CloseAsync();
            if (look.Size.Width >= 1200)
            {
                page = await OpenAsync(PanelHost.Owner, side.Path, look);
                await page.Locator("#mod-body tr.row-link[data-href^='/tickets/'] td.ticket-cell").First.ClickAsync();
                await page.Locator("#ticket-peek .tk").WaitForAsync();
                await ScanAsync(page, look, side);
                await page.Context.CloseAsync();
            }
        }
        await FinishAsync(mine, staff, side);
    }

    // A tab in that look, on the page as itself (no redirect to sign-in, Denied or Error) in that theme
    private async Task<IPage> OpenAsync(string? signedInAs, string path, (ColorScheme Theme, ViewportSize Size) look)
    {
        IPage page = await panel.OpenAsync(signedInAs, size: look.Size);
        await page.EmulateMediaAsync(new() { ColorScheme = look.Theme });
        IResponse? response = await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.True(response?.Status == 200, $"{path} answered {response?.Status}");
        Assert.Equal(panel.BaseUrl + path.Split('#')[0], page.Url.Split('#')[0]);
        Assert.Equal(Theme(look.Theme), await page.Locator("html").GetAttributeAsync("data-theme"));
        return page;
    }

    // axe on the page as it is now, its findings added to the page's
    private static async Task ScanAsync(IPage page, (ColorScheme Theme, ViewportSize Size) look, Findings findings)
    {
        bool dark = look.Theme == ColorScheme.Dark;
        string name = $"{Theme(look.Theme)} {look.Size.Width}px";
        string accent = dark ? await page.EvaluateAsync<string>(AccentHex) : "";

        AxeResult result = await page.RunAxe(Wcag22);

        int failed = findings.Failures.Count;
        foreach (AxeResultItem rule in result.Violations)
        {
            // White words on the accent in the dark theme are the owner's choice (2026-12-19: the brand look, about 3:1);
            // PanelStore.OnAccent turns them dark below 3:1, so anything under that still fails. Listed in the file as kept
            AxeResultNode[] kept = rule.Id == "color-contrast" && dark ? rule.Nodes.Where(node => WhiteOnAccent(node, accent)).ToArray() : [];
            AxeResultNode[] nodes = rule.Nodes.Except(kept).ToArray();
            if (kept.Length > 0)
                findings.Kept.Add($"{name}: {Describe(rule, kept)}");
            if (nodes.Length == 0)
                continue;
            string lines = $"{name}: {Describe(rule, nodes)}";
            if (rule.Impact is "serious" or "critical")
                findings.Failures.Add(lines);
            else
                findings.Notes.Add(lines);
        }
        foreach (AxeResultItem rule in result.Incomplete)
            findings.Unsure.Add($"{name}: {Describe(rule, rule.Nodes)}");
        Directory.CreateDirectory(Axe);
        if (findings.Failures.Count > failed)
            await page.ScreenshotAsync(new() { Path = Path.Combine(Axe, $"{findings.File} {name.Replace(' ', '-')}.png"), FullPage = true });
    }

    // Each page's file, the other violations printed, then one failure listing every serious or critical one
    private async Task FinishAsync(params Findings[] pages)
    {
        foreach (Findings page in pages)
        {
            await File.WriteAllTextAsync(Path.Combine(Axe, page.File + ".txt"),
                $"{page.Name} ({page.Path})\n\nFails\n{Lines(page.Failures)}\n\nOther violations\n{Lines(page.Notes)}\n\n"
                + $"Kept by choice (white on the accent, dark theme)\n{Lines(page.Kept)}\n\nFor a person to check (axe couldn't decide)\n{Lines(page.Unsure)}\n");
            if (page.Notes.Count > 0)
                output.WriteLine($"{page.Name}: {page.Notes.Count} other violation(s)\n  {string.Join("\n  ", page.Notes)}");
            // On GitHub, a line in the run's summary for a page with anything to fix
            if ((page.Failures.Count > 0 || page.Notes.Count > 0) && Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
                File.AppendAllText(summary, $"- axe, {page.Name}: {page.Failures.Count} serious or critical, {page.Notes.Count} other (browser-results/axe/{page.File}.txt)\n");
        }
        var failing = pages.Where(p => p.Failures.Count > 0).ToList();
        Assert.True(failing.Count == 0, string.Join("\n", failing.Select(p =>
            $"{p.Name}: {p.Failures.Count} serious or critical axe violation(s), see axe/{p.File}.txt\n  {string.Join("\n  ", p.Failures)}")));
    }

    private static string Lines(List<string> lines) => lines.Count == 0 ? "None" : string.Join("\n", lines);

    private sealed record Findings(string Name, string Path)
    {
        public List<string> Failures { get; } = new();
        public List<string> Notes { get; } = new();
        public List<string> Unsure { get; } = new();
        public List<string> Kept { get; } = new();
        public string File => string.Concat(Name.Select(c => char.IsLetterOrDigit(c) ? c : '-'));
    }

    // The theme's accent as #rrggbb, as axe writes colours
    private const string AccentHex = """
        () => {
          const probe = document.createElement('i');
          probe.style.color = 'var(--accent)';
          document.body.appendChild(probe);
          const rgb = getComputedStyle(probe).color.match(/\d+(\.\d+)?/g).slice(0, 3);
          probe.remove();
          return '#' + rgb.map(n => Math.round(+n).toString(16).padStart(2, '0')).join('');
        }
        """;

    // A contrast failure of white on the accent at 3:1 or more (axe's check data: fgColor, bgColor, contrastRatio)
    private static bool WhiteOnAccent(AxeResultNode node, string accent)
    {
        foreach (AxeResultCheck check in node.Any ?? [])
        {
            if (check.Id != "color-contrast" || check.Data?.ToString() is not { Length: > 0 } json || !json.TrimStart().StartsWith('{'))
                continue;
            using JsonDocument data = JsonDocument.Parse(json);
            JsonElement root = data.RootElement;
            return root.TryGetProperty("fgColor", out JsonElement fg) && fg.GetString() == "#ffffff"
                && root.TryGetProperty("bgColor", out JsonElement bg) && string.Equals(bg.GetString(), accent, StringComparison.OrdinalIgnoreCase)
                && root.TryGetProperty("contrastRatio", out JsonElement ratio) && ratio.GetDouble() >= 3;
        }
        return false;
    }

    // One rule and where it failed: its impact, id and help, then each element's selector and what to fix
    private static string Describe(AxeResultItem rule, AxeResultNode[] nodes)
    {
        var text = new StringBuilder($"[{rule.Impact ?? "?"}] {rule.Id}: {rule.Help} ({rule.HelpUrl})");
        foreach (AxeResultNode node in nodes.Take(10))
        {
            text.Append("\n      ").Append(node.Target?.ToString() ?? "").Append("  ").Append(Squash(node.Html, 160));
            // What failed: one of the "any" checks would have passed it, every "all" and "none" check must
            string why = string.Join("; ", new[] { node.Any, node.All, node.None }.Where(c => c != null).SelectMany(c => c!)
                .Select(c => c.Message).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct());
            if (why.Length > 0)
                text.Append("\n        ").Append(Squash(why, 300));
        }
        if (nodes.Length > 10)
            text.Append($"\n      ... and {nodes.Length - 10} more");
        return text.ToString();
    }

    private static string Squash(string? text, int most)
    {
        string flat = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= most ? flat : flat[..most] + "...";
    }

    private static string Theme(ColorScheme theme) => theme == ColorScheme.Light ? "light" : "dark";

    private static string Axe => System.IO.Path.Combine(PanelHost.Results, "axe");
}
