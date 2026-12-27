namespace GmmPanel.Data;

// A page of the owner's own (Site settings, Pages): its text here, its name, address, title and where it's linked in
// PanelData.Pages under the same Id, as for the panel's pages (SitePages)
public sealed class OwnPage
{
    public string Id { get; set; } = "";     // "own-1a2b3c4d"; the page is at /pages/<Id>, or the address the owner gave it
    public string Text { get; set; } = "";   // Empty hides the page
    public bool Accent { get; set; } = true;   // The first button in each card has the accent color
    public const string Prefix = "own-";
    public const int Max = 10;

    // One typed into panel.json by hand can have no id, another page's, or one that isn't "own-...", and every page draws the links to
    // all of them. It gets one here, the same each time the file is read, and the name and address given for its old id come along
    public static void FixIds(PanelData data)
    {
        var ids = new HashSet<string>();
        foreach (OwnPage page in data.OwnPages.Where(p => !IsId(p.Id) || !ids.Add(p.Id)).ToList())
        {
            string made = SitePages.SlugOf(SitePages.IsOwn(page.Id) ? page.Id[Prefix.Length..] : page.Id), id = Prefix + (made.Length > 0 ? made : "page"), first = id;
            for (int n = 2; !ids.Add(id); n++)
                id = $"{first}-{n}";
            if (SitePages.All.Append(SitePages.Appeal).All(p => p.Id != page.Id) && !data.OwnPages.Any(p => p != page && p.Id == page.Id) && data.Pages.Remove(page.Id, out PageName? name))
                data.Pages[id] = name;
            page.Id = id;
        }
    }

    // For its address, its form and its banner's file name
    private static bool IsId(string id) => SitePages.IsOwn(id) && id.Length > Prefix.Length && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    // What its text says:
    //   A line above the cards
    //   ## [star] A name | What it is in a few words
    //   Words, with **Markdown**
    //   - A point
    //   [Get it](https://...) [Read more](https://...)
    // "## " starts a card, and a line of only links is a row of buttons. The lines before the first card have no name
    public sealed record Card(string? Icon, string Title, string About, List<Line> Lines);
    public sealed record Line(string Kind, string Text, List<(string Text, string Href)> Links);   // Kind: text, point or links

    public static List<Card> Read(string text)
    {
        var cards = new List<Card>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith("## "))
            {
                string[] parts = line[3..].Split('|', 2, StringSplitOptions.TrimEntries);
                var (icon, title) = Pages.VipModel.IconOf(parts[0]);
                cards.Add(new(icon, title, parts.ElementAtOrDefault(1) ?? "", new()));
                continue;
            }
            if (cards.Count == 0)
                cards.Add(new(null, "", "", new()));
            cards[^1].Lines.Add(Markdown.OnlyLinks(line) is { } links ? new("links", "", links)
                : line.StartsWith("- ") || line.StartsWith("* ") ? new("point", line[2..].TrimStart(), new()) : new("text", line, new()));
        }
        return cards;
    }
}
