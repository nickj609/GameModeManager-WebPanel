using System.Text.RegularExpressions;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// The server rules, for everyone: the owner's text from Site settings, one rule per line, numbered; "## " lines start a
// section and "! " ones are a warning, as in MOTDManager's rules.md. Each rule may use a little Markdown (Data/Markdown.cs:
// bold, italic, code, links). No rules: the page isn't there.
[EnableRateLimiting("public")]
public partial class RulesModel : PanelPage
{
    private readonly PanelStore _store;

    public RulesModel(PanelStore store)
    {
        _store = store;
    }

    // Warnings: a second one in a section is the smaller line under the first
    public sealed record Section(string? Title, List<string> Rules)
    {
        public List<string> Warnings { get; } = new();
    }
    public List<Section> Sections { get; } = new();

    public IActionResult OnGet()
    {
        Sections.AddRange(ParseRules(_store.Current.Rules));
        return Sections.Count == 0 || !FeatureOn("rules") ? NotFound() : Page();
    }

    // "1. " in front of a rule: the page numbers them itself
    [GeneratedRegex(@"^\d{1,2}[.)]\s+")]
    private static partial Regex Numbered();

    public static List<Section> ParseRules(string text) => Parse(text, true);

    // The same sections for the VIP and Privacy pages' text, where "! " and "1. " are only words
    public static List<Section> Parse(string text, bool rules = false)
    {
        var sections = new List<Section>();
        Section? current = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith("##"))
            {
                current = new Section(line.TrimStart('#').Trim(), new());
                sections.Add(current);
                continue;
            }
            if (current == null)
            {
                current = new Section(null, new());
                sections.Add(current);
            }
            if (rules && line.StartsWith("! "))
            {
                current.Warnings.Add(line[2..].TrimStart());
                continue;
            }
            // A list marker ("- " or "* ") may start the line; "**bold**" may too
            line = line.StartsWith("- ") || line.StartsWith("* ") ? line[2..].TrimStart() : line;
            current.Rules.Add(rules ? Numbered().Replace(line, "") : line);
        }
        return sections.Where(s => s.Rules.Count > 0 || s.Warnings.Count > 0 || s.Title != null).ToList();
    }

    // A rule as players read it: without its punishments after the last "|" (RuleBook), which are for staff, even when they
    // were mistyped and staff can't use them yet ("| ban 1x")
    public static string Shown(string rule) => RuleBook.Split(rule) switch
    {
        { Steps: not null } read => read.Text,
        { Problem: not null } => rule[..rule.LastIndexOf('|')].TrimEnd(),
        var words => words.Text
    };
}
