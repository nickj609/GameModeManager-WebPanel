using System.Text.RegularExpressions;

// One word for each thing, on every page (the glossary in the gmm-panel-dev skill's ui-rules.md): the English texts, which
// are en.json's keys, don't use the words the glossary replaces. Allowed holds the real exceptions, each with why.
// The staff all-servers page as "Dashboard", "Mute and gag" for both, and "Display name" have no word to look for: check
// those by eye
internal static class Glossary
{
    public sealed record Term(string Use, Regex Not);

    public static readonly Term[] Terms =
    {
        new("Connect", new(@"\b[Jj]oin(s|ed|ing)?\b")),
        new("Last seen", new(@"\b[Ll]ast (online|on)\b")),
        new("Online for", new(@"^On for\b")),
        new("Top players this week", new(@"\b(Regulars|Most played) this week\b")),
        new("Linked accounts", new(@"\bShared IPs\b")),
        new("Appeals & reports", new(@"\b[Tt]ickets?\b")),
        new("Sign in through Steam", new(@"\b[Ss]ign in with Steam\b")),
        new("Site name", new(@"\b[Cc]ommunity name\b")),
        new("Expired", new(@"^Ended\b")),   // A ban or mute whose end has passed
    };

    // Texts that keep a word the glossary replaces, and why
    public static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["Join our Discord"] = "Discord's own word: people join a Discord server",
        ["Join our Discord at discord.gg/..."] = "Discord's own word",
    };

    // Until the design review's renames are all in, these show as warnings; then they're problems like the rest
    public static readonly bool Enforced = false;

    public static List<string> Check(ICollection<string> english)
    {
        var lines = new List<string>();
        foreach (string text in english.Where(text => !Allowed.ContainsKey(text)))
            foreach (Term term in Terms)
                if (term.Not.Match(text) is { Success: true } found)
                    lines.Add($"'{Short(text)}' says \"{found.Value}\": the glossary says \"{term.Use}\" (or add it to Glossary.Allowed, with why)");
        lines.AddRange(Allowed.Keys.Where(text => !english.Contains(text)).Select(text => $"Glossary.Allowed has '{text}', which en.json no longer has"));
        return lines;
    }

    private static string Short(string text)
    {
        text = text.Replace("\n", " / ");
        return text.Length <= 80 ? text : text[..77] + "...";
    }
}
