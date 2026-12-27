using System.Text.RegularExpressions;

namespace GmmPanel.Data;

// How an audit entry's action reads on the Audit log page, as GitHub's audit log reads: what was done, in words, verb first
// ("Turned off Store", "Accepted Dev player's appeal", "Set gravity to Low"), a console line or a rare command's raw
// parameters as code, and any other fact on a line under it (Note). The log keeps what was written (exports and old
// entries are unchanged); this only words it, so entries written before it read as well as they can. Unknown actions get a
// capital. No ticket or task ids: they mean nothing to a person (a search still finds them).
// In English in every language, on purpose: the log is one record for all panel admins, its search and its exports, so two
// admins who read the panel in different languages quote and find the same line.
public static partial class AuditText
{
    // Player: the one the action is about, when it names one. Title holds Who.Shown (their name, else the SteamID), so the
    // page can link it to the player and put a name to a SteamID it knows
    public sealed record Action(string Title, string? Code, string? Note = null, Who? Player = null);
    public sealed record Who(string SteamId, string Shown);

    private static readonly (Regex Pattern, string Title)[] Rules =
    {
        (new(@"^sign in$"), "Signed in"),
        (new(@"^connect$"), "Server connection"),
        (new(@"^link add (.+)$"), "Added community link $1"),
        (new(@"^link edit (.+)$"), "Edited community link $1"),
        (new(@"^link remove (.+)$"), "Removed community link $1"),
        (new(@"^link card (.+) True$"), "Turned on the Discord card for $1"),
        (new(@"^link card (.+) False$"), "Turned off the Discord card for $1"),
        (new(@"^menu link add (.+)$"), "Added menu link $1"),
        (new(@"^menu link edit (.+)$"), "Edited menu link $1"),
        (new(@"^menu link remove (.+)$"), "Removed menu link $1"),
        (new(@"^menu name (.+)$"), "Renamed the menu to $1"),
        (new(@"^rules$"), "Updated the rules"),
        (new(@"^(benefits|vip page)$"), "Updated the VIP page"),
        (new(@"^site look$"), "Updated the appearance"),
        (new(@"^site look reset$"), "Reset the appearance"),
        // "page <id> <label> <address>": by its label, else its id
        (new(@"^page \S+ (\S.*?) /\S*$"), "Updated the $1 page"),
        (new(@"^page (\S+)  ?/\S*$"), "Updated the $1 page"),
        (new(@"^page (.+)$"), "Updated page $1"),
        (new(@"^permissions$"), "Updated permissions"),
        (new(@"^retention$"), "Updated retention"),
        (new(@"^player forgotten$"), "Deleted a player's data"),
        (new(@"^discord settings$"), "Updated the Discord settings"),
        (new(@"^map picture (.+)$"), "Uploaded map picture $1"),
        (new(@"^background name (.+)$"), "Renamed background $1"),
        (new(@"^background (.+)$"), "Uploaded background $1"),
        (new(@"^delete map picture (.+)$"), "Deleted map picture $1"),
        (new(@"^delete background (.+)$"), "Deleted background $1"),
        (new(@"^add server (.+)$"), "Added server $1"),
        (new(@"^remove server (.+)$"), "Removed server $1"),
        (new(@"^new token for (.+)$"), "Reissued the token for $1"),
        (new(@"^server (\S+) display name cleared$"), "Cleared the display name of $1"),
        (new(@"^server (\S+) display name (.+)$"), "Set the display name of $1 to $2"),
        (new(@"^server (\S+) about changed$"), "Changed the description of $1"),
        (new(@"^server (\S+) about cleared$"), "Cleared the description of $1"),
        (new(@"^agent address (.+)$"), "Set the agent address to $1"),
        (new(@"^appeal sent$"), "Sent an appeal"),
        (new(@"^(report|appeal) reply$"), "Replied to their $1"),
        (new(@"^signed out (everywhere|elsewhere)$"), "Signed out $1"),
        (new(@"^backup schedule$"), "Updated the backup schedule"),
        (new(@"^backup now$"), "Backed up now"),
        (new(@"^backup restore cancelled$"), "Cancelled a backup restore"),
    };

    public static Action Describe(string what) => Describe(what, null);

    // before: for a Features save written as the whole list (before only the changes were written), the save before it, so
    // the page can say what changed; null compares it with how a new panel starts
    public static Action Describe(string what, string? before)
    {
        what = what.Trim();
        // Features: what changed, in words. New entries list only the changes; old ones the whole list
        if (what.StartsWith("features changed:", StringComparison.Ordinal))
            return new(FeatureWords(Items(what["features changed:".Length..]).ToList()), null);
        if (what.StartsWith("features: ", StringComparison.Ordinal))
        {
            var now = State(Items(what["features: ".Length..]));
            var then = State(before != null && before.StartsWith("features: ", StringComparison.Ordinal) ? Items(before["features: ".Length..]) : Enumerable.Empty<(string, string)>());
            return new(FeatureWords(now.Where(item => then.GetValueOrDefault(item.Key) != item.Value).Select(item => (item.Key, item.Value)).ToList()), null);
        }
        // Integrations, from before Features: the values as they were saved
        Match settings = Settings().Match(what);
        if (settings.Success)
            return new("Updated integrations", settings.Groups[1].Value.Trim() is { Length: > 0 } values ? values : null);
        if ((Tickets(what) ?? Tasks(what) ?? People(what) ?? Exports(what)) is { } named)
            return named;
        foreach (var (pattern, title) in Rules)
            if (pattern.IsMatch(what))
                return new(Capital(Upper(pattern.Replace(what, title))), null);
        // A server command (CommandService): its id as words, its parameters as they were sent
        Match command = Command().Match(what);
        if (command.Success)
            return Sentence(command.Groups[1].Value, command.Groups[2].Value.Trim())
                ?? new(Capital(command.Groups[1].Value.Replace('_', ' ')), command.Groups[2].Value.Trim() is { Length: > 0 } code ? code : null);
        return new(Capital(what), null);
    }

    // The detail the page shows under an action, or null when it only repeats it: a ticket's id, or a command's "sent to
    // the plugin" echo (which plugin it went to stays)
    public static string? Detail(string what, string detail, bool ok)
    {
        detail = detail.Trim();
        if (detail.Length == 0 || TicketReply().IsMatch(what.Trim()))
            return null;
        if (ok && what.StartsWith("moderate ", StringComparison.Ordinal) && SentTo().Match(detail) is { Success: true } sent)
            return $"Sent to {sent.Groups[1].Value}";
        return detail;
    }

    // For searching and the exports: the title, the code and the note together, as they show
    public static string Text(string what) => Text(Describe(what));
    public static string Text(Action a) => string.Join(" ", new[] { a.Title, a.Code, a.Note }.Where(part => !string.IsNullOrEmpty(part)));

    // ---------- Appeals and reports: what was done to whom, without the ticket's id ----------

    private static Action? Tickets(string what)
    {
        Match m = TicketAct().Match(what);
        if (m.Success)
        {
            Who who = Person(m.Groups[4].Value, m.Groups[5].Value);
            string title = (m.Groups[1].Value, m.Groups[3].Value) switch
            {
                ("appeal", "accepted") => $"Accepted {Possessive(who.Shown)} appeal",
                ("appeal", "rejected") => $"Rejected {Possessive(who.Shown)} appeal",
                ("report", "closed") => $"Closed the report on {who.Shown}",
                ("report", var act) => $"{Verb(act.Replace("sa-", ""))} {who.Shown} after a report",
                var (kind, act) => $"{Capital(kind)} {act} {who.Shown}"
            };
            return new(title, null, null, who);
        }
        Match comment = TicketComment().Match(what);
        if (comment.Success)
        {
            string which = comment.Groups[1].Value == "appeal" ? "an appeal" : "a report";
            return new(comment.Groups[2].Success ? $"Replied to {which}" : $"Commented on {which}", null);
        }
        return null;
    }

    // ---------- Tasks: which one, in words ----------

    private static Action? Tasks(string what)
    {
        Match scheduled = TaskScheduled().Match(what);
        if (scheduled.Success)
            return new("Scheduled a task", null, $"{Plain(scheduled.Groups[1].Value)} · {scheduled.Groups[2].Value}");
        Match task = TaskAct().Match(what);
        if (!task.Success)
            return null;
        string title = task.Groups[1].Value switch { "pause" => "Paused a task", "resume" => "Resumed a task", "delete" => "Deleted a task", var other => $"Task {other}" };
        return new(title, null, task.Groups[2].Success ? Plain(task.Groups[2].Value) : null);
    }

    // A task's own line ("Set next mode: Battle Ball") without the colon the page doesn't show
    private static string Plain(string text) => text.Trim().Replace(": ", " ");

    // ---------- Panel admins, staff notes and reports: the person by name ----------

    private static Action? People(string what)
    {
        Match admin = PanelAdmin().Match(what);
        if (admin.Success)
        {
            Who who = Person(admin.Groups[2].Value, admin.Groups[3].Value);
            return new($"{(admin.Groups[1].Value == "add" ? "Added" : "Removed")} panel admin {who.Shown}", null, null, who);
        }
        Match note = StaffNote().Match(what);
        if (note.Success)
        {
            Who who = Person("", note.Groups[2].Value);
            return new($"{(note.Groups[1].Value == "added" ? "Added" : "Deleted")} a staff note on {who.Shown}", null, null, who);
        }
        Match report = ReportSent().Match(what);
        if (report.Success)
        {
            string target = report.Groups[1].Value;
            Match named = Named().Match(target);
            Who? who = named.Success ? Person(named.Groups[1].Value, named.Groups[2].Value) : SteamId().IsMatch(target) ? Person("", target) : null;
            return new($"Reported {who?.Shown ?? target}", null, null, who);
        }
        return null;
    }

    // ---------- Exports and backups: what, with the filters or the parts on the line under it ----------

    private static Action? Exports(string what)
    {
        Match audit = AuditExport().Match(what);
        if (audit.Success)
            return new($"Exported the audit log as {audit.Groups[1].Value.ToUpperInvariant()}", null, audit.Groups[2].Value);
        Match list = ListExport().Match(what);
        if (list.Success)
            return new($"Exported the {list.Groups[2].Value} list as {list.Groups[1].Value.ToUpperInvariant()}", null, list.Groups[3].Value);
        Match backup = Backup().Match(what);
        if (backup.Success)
            return new(backup.Groups[1].Value switch { "downloaded" => "Downloaded a backup", "restored" => "Restored a backup", _ => "Restored a backup, waiting for a restart" },
                null, backup.Groups[2].Value.Length > 0 ? backup.Groups[2].Value : null);
        return null;
    }

    // ---------- Server commands ----------

    // The commands as sentences ("Set gravity to Low"); one it doesn't know keeps its words and parameters. Values can hold
    // spaces ("line=mp_restartgame 1"), so the parameters split before each "name="
    private static Action? Sentence(string id, string parameters)
    {
        var a = ArgSplit().Split(parameters).Where(p => p.Contains('=')).Select(p => p.Split('=', 2))
            .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1].Trim());
        string Get(string key) => a.TryGetValue(key, out string? value) ? value : "";
        string note = string.Join(" · ", new[] { Length(Get("minutes")), Get("reason") }.Where(x => x.Length > 0));
        Who? player = SteamId().IsMatch(Get("steamid")) ? Person(Get("name"), Get("steamid")) : null;
        string target = player?.Shown ?? Get("steamid");
        return id switch
        {
            "console" when Get("line").Length > 0 => new("Ran a console command", Get("line")),
            "set_value" => new($"Set {Get("setting")} to {Get("value")}", null),
            "set_setting" => new($"Turned {(Get("on") == "true" ? "on" : "off")} {Get("setting")}", null),
            "change_map" => new($"Changed the map to {Get("map")}", null),
            "set_next_map" => new($"Set the next map to {Get("map")}", null),
            "random_map" => new("Changed to a random map", null),
            "change_mode" => new($"Changed the mode to {Get("mode")}", null),
            "set_next_mode" => new($"Set the next mode to {Get("mode")}", null),
            "random_mode" => new("Changed to a random mode", null),
            "start_vote" => new(Get("kind") switch { "map" => $"Started a vote on {Get("map")}", "mode" => $"Started a vote on {Get("mode")}", _ => "Started a random vote" }, null),
            "start_warmup" => new(Get("mode").Length > 0 ? $"Started warmup with {Get("mode")}" : "Started warmup", null),
            "schedule_warmup" => new(Get("mode").Length > 0 ? $"Scheduled warmup with {Get("mode")}" : "Scheduled warmup", null),
            "end_warmup" => new("Ended warmup", null),
            "set_hostname" => new($"Set the hostname to {Get("value")}", null),
            "set_teamname" => new(Get("value").Length > 0 ? $"Set the {Team(Get("team"))} team name to {Get("value")}" : $"Cleared the {Team(Get("team"))} team name", null),
            "set_rotation" => new(Rotation(Get("key"), Get("value")), null),
            "pause" => new("Paused the match", null),
            "unpause" => new("Unpaused the match", null),
            "cancel_pause" => new("Cancelled the pause", null),
            "timeout" => new($"Called a {Team(Get("team"))} timeout", null),
            "replay_round" => new("Replayed this round", null),
            "replay_last" => new("Replayed the last round", null),
            "restore_round" => new($"Went back to round {Get("round")}", null),
            "freeze" => new(Get("on") == "true" ? "Froze the players" : "Unfroze the players", null),
            "end_round" => new("Ended the round", null),
            "restart_match" => new("Restarted the match", null),
            "run_action" => new($"Ran action {(Get("action").Length > 0 ? Get("action") : Get("name"))}", null),
            "matchzy" => new($"Ran MatchZy {Get("action")}", null),
            "plugin" when Get("plugin").Length > 0 => new($"{Get("action") switch { "load" => "Loaded", "unload" => "Unloaded", "reload" => "Reloaded", var other => Capital(other) }} {Get("plugin")}", null),
            "query" when Get("list").Length > 0 => new($"Read the {Get("list")} list", null),
            "moderate" when Get("action") is "addvip" or "removevip" or "setgroup" or "settime" => new(
                Get("action") switch { "addvip" => "Added VIP ", "removevip" => "Removed VIP ", "setgroup" => "Changed the VIP group of ", _ => "Changed the VIP length of " } + target,
                null, string.Join(" · ", new[] { Get("group"), note }.Where(x => x.Length > 0)) is { Length: > 0 } vip ? vip : null, player),
            // All of the text, "=" and all: it's the last parameter
            "moderate" when Get("action") == "message" => new($"Sent a message to {target}", null, parameters.Split(" text=", 2) is [_, var text] ? text : null, player),
            "moderate" when Get("action") is "addgroup" or "removegroup" => new($"{(Get("action") == "addgroup" ? "Added" : "Removed")} group {Get("name")}", null, Get("flags") is { Length: > 0 } flags ? flags : null),
            "moderate" when Get("action").Length > 0 => new(
                $"{Verb(Get("action").Replace("sa-", ""))}{(target.Length > 0 ? " " + target : "")}", null, note.Length > 0 ? note : null, player),
            _ => null
        };
    }

    // SimpleAdmin's and the panel's own actions in the past tense
    private static string Verb(string action) => action switch
    {
        "ban" => "Banned", "unban" => "Unbanned", "mute" => "Muted", "unmute" => "Unmuted", "gag" => "Gagged", "ungag" => "Ungagged",
        "silence" => "Muted and gagged", "unsilence" => "Lifted the mute and gag on", "warn" => "Warned", "unwarn" => "Removed a warning from",
        "kick" => "Kicked", "slay" => "Slayed", "addadmin" => "Added admin", "removeadmin" => "Removed admin",
        _ => Capital(action.Replace('_', ' '))
    };

    // A length in minutes in words ("1 hour", "3 days", "Permanent")
    private static string Length(string minutes) => !int.TryParse(minutes, out int m) ? minutes
        : m == 0 ? "Permanent"
        : m % 1440 == 0 ? (m == 1440 ? "1 day" : $"{m / 1440} days")
        : m % 60 == 0 ? (m == 60 ? "1 hour" : $"{m / 60} hours")
        : $"{m} min";

    private static string Team(string team) => team.ToLowerInvariant() switch { "ct" => "CT", "t" => "T", _ => team };

    // The Rotation page's rows by their names there
    private static string Rotation(string key, string value)
    {
        string? name = key switch { "maps" => "map rotation", "modes" => "mode rotation", "countSkipped" => "count skipped maps", "rtv" => "RTV / Nominate", "whenEmpty" => "rotate when empty", _ => null };
        if (name != null && value is "true" or "false")
            return $"Turned {(value == "true" ? "on" : "off")} {name}";
        return key switch
        {
            "interval" => $"Set the mode to change every {value} maps",
            "modeVote" => value == "vote" ? "Set the mode change to a vote" : "Set the mode change to a random mode",
            "emptyMinutes" => $"Set the empty server wait to {value} minutes",
            _ => $"Set rotation {key} to {value}"
        };
    }

    // ---------- Features ----------

    // The parts of a Features save as written: "feature:store off", "stats min kills 100", "hall of fame top 10",
    // "public address https://...". Old switches for single plugins ("k4 on") are left out
    private static IEnumerable<(string Key, string Value)> Items(string list)
    {
        foreach (string part in list.Split(", ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            Match feature = FeatureItem().Match(part);
            if (feature.Success) yield return ("feature:" + feature.Groups[1].Value, feature.Groups[2].Value);
            else if (part.StartsWith("stats min kills ", StringComparison.Ordinal)) yield return ("min kills", part["stats min kills ".Length..]);
            else if (part.StartsWith("hall of fame top ", StringComparison.Ordinal)) yield return ("top", part["hall of fame top ".Length..]);
            else if (part.StartsWith("public address", StringComparison.Ordinal)) yield return ("address", part["public address".Length..].Trim());
        }
    }

    // A whole list as each part stood: a switch it doesn't name was at its default (Features.On), as were the K/D minimum,
    // the hall of fame's size and the public address
    private static Dictionary<string, string> State(IEnumerable<(string Key, string Value)> items)
    {
        var saved = new Dictionary<string, string>();
        foreach (var (key, value) in items)
            saved[key] = value;
        var data = new PanelData();
        foreach (var (key, value) in saved.Where(i => i.Key.StartsWith("feature:", StringComparison.Ordinal)))
            data.Integrations[key] = value == "on";
        var state = Features.All.ToDictionary(f => "feature:" + f.Id, f => Features.On(data, f.Id) ? "on" : "off");
        state["min kills"] = saved.GetValueOrDefault("min kills") ?? new StatsSettings().Minimum.ToString(System.Globalization.CultureInfo.InvariantCulture);
        state["top"] = saved.GetValueOrDefault("top") ?? new StatsSettings().Top.ToString(System.Globalization.CultureInfo.InvariantCulture);
        state["address"] = saved.GetValueOrDefault("address") ?? "";
        return state;
    }

    // What changed, as one line: "Turned off Store and Skins, turned on VIP, set the K/D and HS% boards to 50 kills"
    private static string FeatureWords(IReadOnlyCollection<(string Key, string Value)> changes)
    {
        static string Label(string key) => Features.All.FirstOrDefault(f => "feature:" + f.Id == key).Label ?? key["feature:".Length..];
        var parts = new List<string>();
        var off = changes.Where(c => c.Key.StartsWith("feature:", StringComparison.Ordinal) && c.Value == "off").Select(c => Label(c.Key)).ToList();
        var on = changes.Where(c => c.Key.StartsWith("feature:", StringComparison.Ordinal) && c.Value == "on").Select(c => Label(c.Key)).ToList();
        if (off.Count > 0) parts.Add("turned off " + Join(off));
        if (on.Count > 0) parts.Add("turned on " + Join(on));
        foreach (var (key, value) in changes)
        {
            if (key == "min kills") parts.Add($"set the K/D and HS% boards to {value} kills");
            else if (key == "top") parts.Add($"set the hall of fame to the top {value}");
            else if (key == "address") parts.Add(value.Length > 0 ? $"set the public address to {value}" : "cleared the public address");
        }
        return parts.Count == 0 ? "Saved features, nothing changed" : Capital(string.Join(", ", parts));
    }

    // Every switch as it is (defaults included), the K/D minimum, the hall of fame's size and the public address: taken before
    // a Features save and after it, for FeatureChanges
    public static string FeatureState(PanelData data) => string.Join(", ", Features.All.Select(f => $"feature:{f.Id} {(Features.On(data, f.Id) ? "on" : "off")}")
        .Append($"stats min kills {data.Stats.Minimum}").Append($"hall of fame top {data.Stats.Top}").Append($"public address {data.PublicUrl}".TrimEnd()));

    // What a Features save writes to the log: only what's different ("features changed: feature:store off, stats min kills
    // 50"), so the page reads "Turned off Store"
    public static string FeatureChanges(string before, string after)
    {
        var then = State(Items(before));
        return "features changed: " + string.Join(", ", Items(after).Where(i => then.GetValueOrDefault(i.Key) != i.Value).Select(i => i.Key switch
        {
            "min kills" => $"stats min kills {i.Value}",
            "top" => $"hall of fame top {i.Value}",
            "address" => $"public address {i.Value}".TrimEnd(),
            _ => $"{i.Key} {i.Value}"
        }));
    }

    // ---------- Words ----------

    // A name as the entry wrote it, else the SteamID
    private static Who Person(string name, string steamId) => new(steamId, name.Trim().Length > 0 ? name.Trim() : steamId);

    private static string Possessive(string name) => name.EndsWith('s') ? name + "'" : name + "'s";

    // "A", "A and B", "A, B and C"
    private static string Join(IReadOnlyList<string> items) => items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    // File formats and the like in capitals ("(csv)" reads "(CSV)")
    private static string Upper(string text) => Formats().Replace(text, m => m.Value.ToUpperInvariant());

    [GeneratedRegex(@"^([a-z]+(?:_[a-z]+)*)((?: \S+=.*)?)$")] private static partial Regex Command();
    [GeneratedRegex(@"\b(csv|json)\b")] private static partial Regex Formats();
    [GeneratedRegex(@"^task \S+ (pause|resume|delete)(?:: (.+))?$")] private static partial Regex TaskAct();
    [GeneratedRegex(@"^task scheduled: (.+) \((.+)\)$")] private static partial Regex TaskScheduled();
    [GeneratedRegex(@" (?=[a-z_]+=)")] private static partial Regex ArgSplit();
    [GeneratedRegex(@"^integrations: ?(.*)$")] private static partial Regex Settings();
    [GeneratedRegex(@"^feature:([a-z]+) (on|off)$")] private static partial Regex FeatureItem();
    [GeneratedRegex(@"^(appeal|report) (\S+) (\S+) \((.*?) ?(\d{17})\)$")] private static partial Regex TicketAct();
    [GeneratedRegex(@"^(appeal|report) \S+ comment( \(shown to the writer\))?$")] private static partial Regex TicketComment();
    [GeneratedRegex(@"^(appeal|report) reply$")] private static partial Regex TicketReply();
    [GeneratedRegex(@"^panel admin (add|remove) (.*) \((\d{17})\)$")] private static partial Regex PanelAdmin();
    [GeneratedRegex(@"^note (added|deleted) on (\d{17})$")] private static partial Regex StaffNote();
    [GeneratedRegex(@"^report sent about (.+)$")] private static partial Regex ReportSent();
    [GeneratedRegex(@"^(.*) \((\d{17})\)$")] private static partial Regex Named();
    [GeneratedRegex(@"^7656119\d{10}$")] private static partial Regex SteamId();
    [GeneratedRegex(@"^audit export (csv|json) \((.+)\)$")] private static partial Regex AuditExport();
    [GeneratedRegex(@"^list export (csv|json) (\S+) \((.+)\)$")] private static partial Regex ListExport();
    [GeneratedRegex(@"^backup (downloaded|restored|restore waiting for a restart) ?\(?(.*?)\)?$")] private static partial Regex Backup();
    [GeneratedRegex(@": sent to (.+?)(?: \([^)]*\))?\.(?: Check its list in a moment\.)?$")] private static partial Regex SentTo();
}
