using System.Text.RegularExpressions;

namespace GmmPanel.Data;

// The Servers page's chat commands, as the owner writes them (Site settings, Appearance):
//   ## Surf, Bhop | Timers and records
//   !r Back to the start
//   Your best times are saved
// "## " starts a group, with a line about it after "|". A line that starts with ! or / is a command and what it does, any other
// is only words. MOTDManager's way of writing one works too: - `!r` Back to the start
// A group is for the modes its title names (GameModes.Grouped). One called "Every mode", or without a title, is for all of them
public sealed partial record CommandGroup(string Title, string About, List<(string Command, string Text)> Lines)
{
    public const int MaxText = 16000;   // A hundred modes' worth

    private static readonly Lazy<HashSet<string>> EveryMode = new(() => Lang.Languages.SelectMany(l => new[]
        { Lang.In(l.Code, () => Lang.T("Every mode")), Lang.In(l.Code, () => Lang.T("All modes")) }).ToHashSet(StringComparer.OrdinalIgnoreCase));

    public bool ForAll => Title.Length == 0 || EveryMode.Value.Contains(Title);   // In whichever language the owner writes

    public bool Typed => Lines.Any(l => l.Command.Length > 0);   // Has a command, not only words

    [GeneratedRegex(@"^(?:`([!/][^`]+)`|([!/][^\s|`]+))\s*\|?\s*(.*)$")]
    private static partial Regex Command();

    public static List<CommandGroup> Read(string text)
    {
        var groups = new List<CommandGroup>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith("##"))
            {
                string[] parts = line.TrimStart('#').Split('|', 2, StringSplitOptions.TrimEntries);
                groups.Add(new(parts[0], parts.ElementAtOrDefault(1) ?? "", new()));
                continue;
            }
            if (groups.Count == 0)
                groups.Add(new("", "", new()));
            if (line.StartsWith("- ") || line.StartsWith("* "))
                line = line[2..].TrimStart();
            Match found = Command().Match(line);
            groups[^1].Lines.Add(found.Success ? (found.Groups[1].Value + found.Groups[2].Value, found.Groups[3].Value) : ("", line));
        }
        return groups;
    }
}
