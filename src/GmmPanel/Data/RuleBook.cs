using System.Text.RegularExpressions;
using GmmPanel.Pages;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Data;

// Punishment presets on the rules (Site settings, Pages, Rules): a rule line may end in "| " and what staff do for it, a step
// per offence, the last one for every offence after:
//   No cheats, scripts or exploits. | ban 1w, 30d, permanent
//   No mic spam. | warn, mute 1h, 1d
// Actions: ban, mute, gag, silence (mute and gag), warn, kick; a step with only a length keeps the step before's action.
// Lengths: 30m, 2h, 1d, 1w, permanent. Staff who punish from the panel (a player's Act, Moderate) pick the rule: the panel fills
// the action, the length for that player's offence (Offences counts the earlier ones it recorded) and the reason, which names
// the rule ("Rule 4 · No cheats"). The public bans list links a reason naming a rule to it. Panel-side only: GameModeManager
// and CS2-SimpleAdmin don't know presets, so in-game commands take what staff type.
public static partial class RuleBook
{
    public sealed record Step(string Action, int Minutes);   // Minutes: 0 = permanent; -1 for warn and kick
    public sealed record Rule(int Number, string Text, string Key, List<Step> Steps);

    public static readonly string[] Actions = { "ban", "mute", "gag", "silence", "warn", "kick" };
    public const int MaxSteps = 6, MaxMinutes = 5256000;   // 10 years, as CommandCatalog allows
    public const int MaxReason = 128;

    public static bool Timed(string action) => action is "ban" or "mute" or "gag" or "silence";

    // Every rule, numbered right through as the Rules page numbers them
    public static List<Rule> Read(string? text)
    {
        var rules = new List<Rule>();
        foreach (var section in RulesModel.Parse(text ?? ""))
            foreach (string line in section.Rules)
            {
                var (shown, steps, _) = Split(line);
                rules.Add(new Rule(rules.Count + 1, shown, Key(shown), steps ?? new()));
            }
        return rules;
    }

    // A rule line's words and its preset: the part after the last "|" when it starts with an action. Problem: it starts with
    // one but isn't a preset (Site settings won't save it); the line then stays as written
    public static (string Text, List<Step>? Steps, string? Problem) Split(string line)
    {
        int bar = line.LastIndexOf('|');
        if (bar < 0)
            return (line, null, null);
        string preset = line[(bar + 1)..].Trim();
        string first = preset.Split(new[] { ' ', ',' }, 2)[0].ToLowerInvariant();
        if (!Actions.Contains(first))
            return (line, null, null);
        var (steps, problem) = Steps(preset);
        return steps == null ? (line, null, problem) : (line[..bar].TrimEnd(), steps, null);
    }

    // "warn, ban 1d, 1w, permanent": the steps, or what's wrong (Site settings says it with the rule's number)
    public static (List<Step>? Steps, string? Problem) Steps(string preset)
    {
        var steps = new List<Step>();
        string? action = null;
        foreach (string part in preset.Split(',', StringSplitOptions.TrimEntries))
        {
            string[] words = part.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length is 0 or > 2)
                return (null, F("A step is an action and a length, like {0}.", "ban 1d"));
            int at = 0;
            if (Actions.Contains(words[0]))
                action = words[at++];
            if (action == null)
                return (null, F("Start with an action, one of {0}.", string.Join(", ", Actions)));
            string? length = words.ElementAtOrDefault(at);
            if (words.Length > at + 1)
                return (null, F("A step is an action and a length, like {0}.", "ban 1d"));
            if (!Timed(action))
            {
                if (length != null)
                    return (null, F("{0} has no length.", action));
                steps.Add(new Step(action, -1));
            }
            else if (length == null)
                return (null, F("{0} needs a length, like {1}.", action, action + " 1d"));
            else if (Minutes(length) is int minutes)
                steps.Add(new Step(action, minutes));
            else
                return (null, F("{0} isn't a length. Use {1}.", length, "30m, 2h, 1d, 1w, permanent"));
        }
        return steps.Count > MaxSteps ? (null, N(MaxSteps, "Up to {0} step.", "Up to {0} steps.")) : (steps, null);
    }

    // "30m", "2h", "1d", "1w", "permanent" (or "perm", "0") as minutes; null when it isn't one
    public static int? Minutes(string length)
    {
        if (length is "permanent" or "perm" or "0")
            return 0;
        var match = LengthWords().Match(length);
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out long n) || n <= 0)
            return null;
        long minutes = n * match.Groups[2].Value switch { "m" => 1, "h" => 60, "d" => 1440, _ => 10080 };
        return minutes <= MaxMinutes ? (int)minutes : null;
    }

    // The first rule line Site settings can't save, and why: "Rule 4: mute needs a length, like mute 1d"
    public static string? Problem(string? text)
    {
        int number = 0;
        foreach (var section in RulesModel.Parse(text ?? ""))
            foreach (string line in section.Rules)
            {
                number++;
                if (Split(line).Problem is string problem)
                    return F("Rule {0} can't be saved. {1}", Num(number), problem);
            }
        return null;
    }

    // What counts someone's earlier offences for a rule: its words, without its icon, Markdown or case, so a rule that moves
    // keeps its count and one that's reworded starts again
    public static string Key(string text) => new(Plain(VipModel.IconOf(text).Text).ToLowerInvariant().Where(char.IsLetterOrDigit).Take(80).ToArray());

    // The step for someone's next offence, with this many before it: the last step repeats
    public static Step? Next(Rule rule, int earlier) => rule.Steps.Count == 0 ? null : rule.Steps[Math.Clamp(earlier, 0, rule.Steps.Count - 1)];

    // The reason it fills: "Rule 4 · No cheats, scripts or exploits." in the site's language (else the staff's), plain, up to
    // 128 characters, without what CS2-SimpleAdmin's reason can't take (quotes, semicolons, backslashes)
    public static string Reason(Rule rule, string? language = null)
    {
        string head = In(language, () => F("Rule {0}", Num(rule.Number)));
        string words = Plain(VipModel.IconOf(rule.Text).Text).Replace('"', '\'').Replace(';', ',').Replace("\\", "/");
        string reason = $"{head} · {words}".Trim();
        return reason.Length <= MaxReason ? reason : reason[..(MaxReason - 1)].TrimEnd() + "…";
    }

    // The rule pickers' words: "4. No cheats, scripts or exploits", what a step does ("Ban · 7 days"), and the note under the
    // picker ("Offence 2 · Ban · 7 days")
    public static string Short(Rule rule)
    {
        string words = Plain(VipModel.IconOf(rule.Text).Text);
        return $"{Num(rule.Number)}. {(words.Length <= 48 ? words : words[..47].TrimEnd() + "…")}";
    }

    public static string Label(Step step) => Timed(step.Action) ? $"{Action(step.Action)} · {Length(step.Minutes)}" : Action(step.Action);

    public static string Action(string action) => action switch
    {
        "ban" => T("Ban"), "mute" => T("Mute"), "gag" => T("Gag"), "silence" => T("Mute and gag"), "warn" => T("Warn"), "kick" => T("Kick"), _ => action
    };

    public static string Length(int minutes) => minutes == 0 ? T("Permanent") : Format.Span(TimeSpan.FromMinutes(minutes));

    public static string Note(Step step, int earlier) => F("Offence {0} · {1}", Num(earlier + 1), Label(step));

    // Owner's Markdown as words: [text](link) as its text, without ** ~~ ` and *
    public static string Plain(string text) => string.Join(' ', MarkdownLink().Replace(text, "$1").Replace("**", "").Replace("~~", "").Replace("`", "").Replace("*", "")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    // Where a reason names a rule, in any of the panel's languages ("Rule 4", "Regel 4", "Правило 4", "rule #4"): its place in
    // the reason and the rule's number; null when it names none of the rules there are
    public static (int Start, int Length, int Number)? Cited(string? reason, int rules)
    {
        if (string.IsNullOrEmpty(reason) || rules == 0)
            return null;
        var match = Citation.Value.Match(reason);
        return match.Success && int.TryParse(match.Groups["n"].Value, out int n) && n >= 1 && n <= rules ? (match.Index, match.Length, n) : null;
    }

    private static readonly Lazy<Regex> Citation = new(() => new Regex(
        @"(?<![\p{L}\p{N}])(?:" + string.Join('|', Languages.Select(l => In(l.Code, () => T("Rule {0}"))).Distinct()
            .Select(t => Regex.Escape(t).Replace(@"\{0}", @"#?(?<n>\d{1,3})"))) + @")(?![\p{L}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)));

    // Text in a language ("" or null: the request's own), as Lang.English does for English
    private static string In(string? code, Func<string> text)
    {
        if (string.IsNullOrEmpty(code) || !Languages.Any(l => l.Code == code))
            return text();
        string before = Current;
        Current = code;
        try
        {
            return text();
        }
        finally
        {
            Current = before;
        }
    }

    [GeneratedRegex(@"^(\d{1,7})(m|h|d|w)$")]
    private static partial Regex LengthWords();

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();
}
