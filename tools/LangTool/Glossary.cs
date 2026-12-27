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
        ["{0} can join the servers again."] = "A ban's end: they may come back, not a connect button",
        ["{0} is removed from the server and can join again."] = "A kick: they may come back",
        ["They can join the servers again."] = "A ban's end: they may come back",
        ["## Tier 1 | $5 a month\nReserved slot | Join when the server is full\nChat tag\n## Tier 2 | $10 a month\nEverything in Tier 1\nExtra health | 110 HP each round"] =
            "The VIP sample: a perk's own words, which the owner rewrites",
        ["Join the server to use the store."] = "GameModeManager's store text (StoreData), shown by its key: rename it there first",
        ["Shared IPs"] = "GameModeManager's column label (SimpleAdminData.Alts), shown by its key: rename it there first",
        ["Most played this week"] = "The featured server's reason on the server list: a server, not the top players",
    };

    // Until the design review's renames are all in, these show as warnings; then they're problems like the rest
    public static readonly bool Enforced = true;

    private static readonly Regex Address = new(@"\]\(/[^)\s]*\)");   // Where a link in a text leads: nobody reads it

    public static List<string> Check(ICollection<string> english)
    {
        var lines = new List<string>();
        foreach (string text in english.Where(text => !Allowed.ContainsKey(text)))
            foreach (Term term in Terms)
                if (term.Not.Match(Address.Replace(text, "]")) is { Success: true } found)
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

// Labels only an older GameModeManager sends, which the panel still translates for the servers that run one
internal static class Older
{
    public static readonly HashSet<string> Labels = new(StringComparer.Ordinal)
    {
        "Unsilence"   // Up to 2.6.0; "Lift mute and gag" since
    };
}
