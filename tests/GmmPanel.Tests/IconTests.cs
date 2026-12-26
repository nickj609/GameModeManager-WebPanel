using System.Text.RegularExpressions;

namespace GmmPanel.Tests;

// Icons are one file that browsers keep (wwwroot/img/icons.svg). A page or script that points at an icon in the page itself
// ("#i-name"), or at one the file doesn't have, would draw nothing and say nothing
public class IconTests
{
    private static readonly string Panel = Path.Combine(Root(), "src", "GmmPanel");
    internal static readonly HashSet<string> Drawn =
        Regex.Matches(File.ReadAllText(Path.Combine(Panel, "wwwroot", "img", "icons.svg")), "<symbol id=\"i-([a-z0-9-]+)\"").Select(m => m.Groups[1].Value).ToHashSet();

    private static IEnumerable<string> Pages => Directory.EnumerateFiles(Path.Combine(Panel, "Pages"), "*.cshtml", SearchOption.AllDirectories);

    [Fact]
    public void EveryIconComesFromTheFile()
    {
        foreach (string page in Pages)
            Assert.DoesNotMatch("""href=\\?["']#i-""", File.ReadAllText(page));
        foreach (string script in new[] { "panel.js", "staff.js" })
            Assert.DoesNotMatch("""(href=|"href", )\\?["']#i-""", File.ReadAllText(Path.Combine(Panel, "wwwroot", "js", script)));
    }

    // Those named in full. One put together ("#i-@icon") is named where it's chosen
    [Fact]
    public void EveryIconAPageNamesIsInTheFile()
    {
        Assert.True(Drawn.Count > 60, $"{Drawn.Count} icons");
        foreach (string page in Pages)
            foreach (Match used in Regex.Matches(File.ReadAllText(page), "#i-([a-z0-9-]+)(?=\\\\?\")"))
                Assert.True(Drawn.Contains(used.Groups[1].Value), $"{Path.GetFileName(page)} draws {used.Value}, which icons.svg doesn't have");
    }

    private static string Root()
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "GmmPanel.slnx")))
            folder = Path.GetDirectoryName(folder) ?? throw new FileNotFoundException("GmmPanel.slnx");
        return folder;
    }
}
