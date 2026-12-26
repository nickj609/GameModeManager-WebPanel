namespace GmmPanel.Data;

// A page of the owner's own (Site settings, Pages): its text here, its name, address, title and where it's linked in
// PanelData.Pages under the same Id, as for the panel's pages (SitePages)
public sealed class OwnPage
{
    public string Id { get; set; } = "";     // "own-1a2b3c4d"; the page is at /pages/<Id>, or the address the owner gave it
    public string Text { get; set; } = "";   // Empty hides the page
    public const string Prefix = "own-";
    public const int Max = 10;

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
