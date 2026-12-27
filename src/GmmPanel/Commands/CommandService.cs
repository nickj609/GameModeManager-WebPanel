using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Html;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Commands;

// Everything GameModeManager's in-game admin menus can do, as commands. The panel checks each one against the server's
// last status before sending it, and GameModeManager checks it again: neither side trusts the other's input.
// docs/wiki/Agent-Protocol.md lists them with their arguments.
public static class CommandCatalog
{
    private sealed record Command(Func<StatusSnapshot, Dictionary<string, string>, string?> Check);

    // Rotation page rows the panel may change, and how each value is checked
    private static readonly Dictionary<string, Func<RotationInfo, string, bool>> RotationKeys = new()
    {
        ["maps"] = (r, v) => v is "true" or "false",
        ["modes"] = (r, v) => v is "true" or "false",
        ["interval"] = (r, v) => int.TryParse(v, out int n) && r.IntervalChoices.Contains(n),
        ["modeVote"] = (r, v) => v is "random" or "vote",
        ["countSkipped"] = (r, v) => v is "true" or "false",
        ["rtv"] = (r, v) => v is "true" or "false",
        ["whenEmpty"] = (r, v) => v is "true" or "false",
        ["emptyMinutes"] = (r, v) => int.TryParse(v, out int n) && r.EmptyChoices.Contains(n)
    };

    // MatchZy's commands that work from the server console. Player-bound ones (ready, coach, bots, smokes, spawns) aren't
    // here: they act on the player who types them.
    private static readonly HashSet<string> MatchZyActions = new()
    {
        "start", "restart", "end", "skipveto", "knife", "playout", "whitelist", "practice", "exitpractice", "pause", "unpause"
    };

    // Console lines the panel won't send: they would show or change the passwords that guard the server and its GOTV
    private static readonly string[] ConsoleBlocked = { "rcon_password", "sv_password", "tv_password", "tv_relaypassword", "rcon" };

    private static readonly Dictionary<string, Command> Commands = new()
    {
        // Modes and maps
        ["change_mode"] = new((s, a) => Has(s.Modes, a, "mode")),
        ["set_next_mode"] = new((s, a) => Has(s.Modes, a, "mode")),
        ["random_mode"] = new((s, a) => s.Modes.Count > 1 ? null : T("This server has only one mode.")),
        ["change_map"] = new((s, a) => Has(s.Maps, a, "map")),
        ["set_next_map"] = new((s, a) => Has(s.Maps, a, "map")),
        ["random_map"] = new((s, a) => s.Modes.FirstOrDefault(m => m.Name == s.Mode.Name)?.Maps.Count > 1 ? null : T("This mode only has one map.")),
        // As the in-game Start vote pages: GG1MapChooser's random map vote, or yes/no on one map or mode
        ["start_vote"] = new((s, a) => a.GetValueOrDefault("kind") == "random" ? (s.Votes.Random ? null : s.Votes.WhyNotRandom ?? T("A vote can't start now."))
            : !s.Votes.CanStart ? s.Votes.Unavailable ?? T("A vote can't start now.")
            : a.GetValueOrDefault("kind") switch
            {
                "map" => Has(s.Maps, a, "map") ?? (a["map"] == s.Map.Name ? T("That's the current map.") : null),
                "mode" => Has(s.Modes, a, "mode") ?? (a["mode"] == s.Mode.Name ? T("That's the current mode.") : null),
                _ => T("Choose a random map vote, or a map or mode to vote on.")
            }),

        // Settings
        ["set_setting"] = new((s, a) =>
        {
            SettingInfo? setting = s.Settings.FirstOrDefault(x => x.Name == a.GetValueOrDefault("setting"));
            if (setting == null)
                return T("That setting isn't on this server.");
            if (a.GetValueOrDefault("on") is not ("true" or "false"))
                return T("Choose on or off.");
            return setting.Cheats && a["on"] == "true" && a.GetValueOrDefault("confirm") != "true" ? T("Turning this on needs a yes to sv_cheats first.") : null;
        }),
        ["set_value"] = new((s, a) =>
        {
            ValueSettingInfo? setting = s.ValueSettings.FirstOrDefault(v => v.Name == a.GetValueOrDefault("setting"));
            if (setting == null)
                return T("That setting isn't on this server.");
            string value = a.GetValueOrDefault("value") ?? "";
            if (!setting.Choices.Contains(value))
                return T("Choose one of the setting's values.");
            return setting.CheatChoices.Contains(value) && a.GetValueOrDefault("confirm") != "true" ? T("That value needs a yes to sv_cheats first.") : null;
        }),

        // Actions
        ["run_action"] = new((s, a) => Has(s.Actions, a, "action")),

        // Warmup
        ["start_warmup"] = new((s, a) => WarmupProblem(s) ?? (s.Warmup.Running ? T("A warmup is already running.") : WarmupMode(s, a))),
        ["schedule_warmup"] = new((s, a) => WarmupProblem(s) ?? WarmupMode(s, a)),
        ["end_warmup"] = new((s, a) => s.Warmup.Unavailable ?? (s.Warmup.Running ? null : T("No warmup is running."))),

        // Rounds, as the in-game Rounds page
        ["pause"] = new((s, a) => s.Rounds.Pause != "Running" ? T("The match is already paused or about to be.")
            : s.Rounds.PauseUnavailable ? T("The match can't be paused in warmup or during a timeout.") : null),
        ["cancel_pause"] = new((s, a) => s.Rounds.Pause == "Pending" ? null : T("No pause is waiting.")),
        ["unpause"] = new((s, a) => s.Rounds.Pause == "Paused" ? null : T("The match isn't paused.")),
        ["timeout"] = new((s, a) => a.GetValueOrDefault("team") is not ("ct" or "t") ? T("Choose CT or T.")
            : s.Rounds.TimeoutsByMatchZy ? T("During a live MatchZy match, timeouts are the players' .tac.")
            : s.Rounds.CanTimeout ? null : T("A timeout can't be called now.")),
        ["replay_round"] = new((s, a) => s.Rounds.Backups.Count >= 1 ? null : T("This round has no backup yet.")),
        ["replay_last"] = new((s, a) => s.Rounds.Backups.Count >= 2 ? null : T("The last round has no backup.")),
        ["restore_round"] = new((s, a) => int.TryParse(a.GetValueOrDefault("round"), out int round) && s.Rounds.Backups.Contains(round) ? null : T("There's no backup for that round.")),
        ["freeze"] = new((s, a) => a.GetValueOrDefault("on") is "true" or "false" ? null : T("Choose on or off.")),

        // The answers to a setting's follow-up question: they name the changed settings in chat, as in game
        ["end_round"] = new((s, a) => FollowUpProblem(a) ?? (s.Rounds.CanEndRound ? null : T("Ending this round would end the match."))),
        ["restart_match"] = new((s, a) => FollowUpProblem(a)),

        // Rotation
        ["set_rotation"] = new((s, a) => RotationKeys.TryGetValue(a.GetValueOrDefault("key") ?? "", out var valid) && valid(s.Rotation, a.GetValueOrDefault("value") ?? "")
            ? null : T("That isn't a rotation setting or value.")),

        // MatchZy
        ["matchzy"] = new((s, a) => s.MatchZy == null ? T("MatchZy isn't loaded on this server.")
            : MatchZyActions.Contains(a.GetValueOrDefault("action") ?? "") ? null : T("That isn't a MatchZy command the panel can run.")),

        // Console: @css/rcon, a fresh sign-in (CommandService.SignInProblem), and never the passwords
        ["console"] = new((s, a) =>
        {
            string line = (a.GetValueOrDefault("line") ?? "").Trim();
            if (line.Length == 0)
                return T("Type a command.");
            if (line.Length > 512 || line.Contains('\n') || line.Contains('\r'))
                return T("One command, up to 512 characters.");
            // Anywhere in the line, as ; runs several commands, and a password's name even inside other text. This stops
            // slips, not someone set on it: the console flag is full control of the server (it can run cfg files and aliases)
            if (line.Split(new[] { ' ', ';', '"', '\t' }).Any(word => ConsoleBlocked.Contains(word.ToLowerInvariant()))
                || ConsoleBlocked.Any(word => word.EndsWith("password", StringComparison.Ordinal) && line.Contains(word, StringComparison.OrdinalIgnoreCase)))
                return T("The panel doesn't send commands that show or change the server's passwords.");
            return s.Console.Available ? null : s.Console.Reason ?? T("The console isn't available on this server.");
        }),

        // The Admin page's server settings: live until the server restarts (its cfgs set them again)
        ["set_hostname"] = new((s, a) => s.Server == null ? Outdated
            : TextProblem(a.GetValueOrDefault("value"), 64, "The hostname", allowEmpty: false)),
        ["set_teamname"] = new((s, a) => s.Server == null ? Outdated
            : a.GetValueOrDefault("team") is not ("ct" or "t") ? T("Choose CT or T.")
            : TextProblem(a.GetValueOrDefault("value"), 32, "A team name", allowEmpty: true)),

        // CounterStrikeSharp's plugins, as css_plugins load / unload / reload: the owner only
        ["plugin"] = new((s, a) =>
        {
            if (s.Plugins == null)
                return Outdated;
            PluginInfo? plugin = s.Plugins.FirstOrDefault(p => p.Name == a.GetValueOrDefault("plugin"));
            if (plugin == null)
                return T("That plugin isn't on this server.");
            if (plugin.Protected)
                return T("GameModeManager can't unload or reload itself from the panel. The link would drop. Restart the server instead.");
            return a.GetValueOrDefault("action") switch
            {
                "load" => plugin.State == "loaded" ? T("It's already loaded.") : null,
                "unload" or "reload" => plugin.State == "loaded" ? null : T("It isn't loaded."),
                _ => T("Choose load, unload or reload.")
            };
        }),

        // A page of one plugin's allow-listed data (read only)
        ["query"] = new((s, a) =>
        {
            if (FindList(s, a) is not (_, DataList list))
                return ListProblem(s, a);
            if (!int.TryParse(a.GetValueOrDefault("page") ?? "1", out int page) || page is < 1 or > 10000)
                return T("That page doesn't exist.");
            string search = a.GetValueOrDefault("search") ?? "";
            if (search.Length > 0 && (!list.Search || TextProblem(search, 64, "The search", false) != null))
                return T("Search by a name or SteamID64, up to 64 characters, without quotes or semicolons.");
            string filter = a.GetValueOrDefault("filter") ?? "";
            // K4-System's K/D and HS% boards: the kills a player needs, digits only
            string min = a.GetValueOrDefault("min") ?? "";
            if (min.Length > 0 && !(int.TryParse(min, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int kills) && kills is >= 1 and <= 100000))
                return T("That filter isn't offered.");
            return filter.Length == 0 || list.Filters.Contains(filter) ? null : T("That filter isn't offered.");
        }),

        // A write through the plugin's own console command (css_addban, css_unban ...), so its caches stay right
        ["moderate"] = new((s, a) =>
        {
            if (FindList(s, a) is not (_, DataList list))
                return ListProblem(s, a);
            DataAction? action = list.Actions.FirstOrDefault(x => x.Id == a.GetValueOrDefault("action"));
            if (action == null)
                return T("That action isn't offered for this list.");
            foreach (string field in action.Fields)
            {
                string value = a.GetValueOrDefault(field) ?? "";
                string? problem = field switch
                {
                    "steamid" => History.IsSteamId(value) ? null : T("Enter a SteamID64 (17 digits, starting 7656119)."),
                    "minutes" => int.TryParse(value, out int minutes) && minutes is >= 0 and <= 5256000 ? null : T("Enter the length in minutes (0 is permanent)."),
                    "text" => TextProblem(value, MaxMessage, "The message", allowEmpty: false),
                    "reason" => TextProblem(value, 128, "The reason", allowEmpty: true),
                    "group" => TextProblem(value, 32, "The group", allowEmpty: false),
                    "amount" => int.TryParse(value, out int amount) && amount is > -1000000 and < 1000000 && amount != 0 ? null : T("Enter an amount other than 0."),
                    "name" => TextProblem(value, 64, "The name", allowEmpty: false),
                    "flags" => value.Trim().Length is > 0 and <= 256 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '@' or '#' or '/' or '_' or ',' or ' ' or '-')
                        ? null : T("Flags look like @css/ban,@css/kick, or a #group. Letters, digits, @ # / _ and commas only."),
                    "immunity" => int.TryParse(value, out int immunity) && immunity is >= 0 and <= 100000 ? null : T("Enter an immunity from 0 to 100000."),
                    _ => null
                };
                if (problem != null)
                    return problem;
            }
            return null;
        }),
    };

    public const int MaxMessage = 160;   // A private message to a player, or a chat line to everyone (Tasks' Send message)

    // Whether a server offers Message on its players: an older GameModeManager, or one without CS2-SimpleAdmin, doesn't
    public static bool CanMessage(ServerView? server) => server is { Online: true } && server.Status?.Data?.FirstOrDefault(d => d.Id == "server" && d.Available)?
        .Lists.FirstOrDefault(l => l.Id == "players")?.Actions.Any(a => a.Id == "message") == true;

    // The same for Ban: CS2-SimpleAdmin's
    public static bool CanBan(ServerView? server) => server is { Online: true } && server.Status?.Data?.FirstOrDefault(d => d.Id == "simpleadmin" && d.Available)?
        .Lists.FirstOrDefault(l => l.Id == "bans")?.Actions.Any(a => a.Id == "ban") == true;

    private static string Outdated => T("This server's GameModeManager is older than the panel. Update it for this.");


    private static (DataSource, DataList)? FindList(StatusSnapshot s, Dictionary<string, string> a)
    {
        DataSource? source = s.Data?.FirstOrDefault(d => d.Id == a.GetValueOrDefault("source") && d.Available);
        DataList? list = source?.Lists.FirstOrDefault(l => l.Id == a.GetValueOrDefault("list"));
        return source != null && list != null ? (source, list) : null;
    }

    private static string ListProblem(StatusSnapshot s, Dictionary<string, string> a)
    {
        if (s.Data == null)
            return Outdated;
        DataSource? source = s.Data.FirstOrDefault(d => d.Id == a.GetValueOrDefault("source"));
        return source == null ? T("That plugin isn't on this server.")
            : !source.Available ? source.Reason ?? F("{0}'s data can't be read.", source.Name)
            : T("That list isn't offered.");
    }

    // History's check, under the name the pages already use
    public static bool IsSteamId(string value) => History.IsSteamId(value);

    // A setting's follow-up names the changed settings: when it's there, it can't be empty
    private static string? FollowUpProblem(Dictionary<string, string> a) =>
        a.TryGetValue("settings", out string? names) ? TextProblem(names, 128, "The setting", allowEmpty: false) : null;

    // A chat line: "say" and text that can't end it (TextProblem, as GameModeManager's CleanText), so it runs nothing else.
    // Tasks' Send message sends these; unlike other console lines they need no fresh sign-in
    public static bool IsChatLine(string line) =>
        line.StartsWith("say ", StringComparison.Ordinal) && TextProblem(line[4..], MaxMessage, "The message", allowEmpty: false) == null;

    // Text that goes into a console command inside quotes: no quotes, semicolons or control characters to break out of it.
    // what names the field ("The hostname"); it reaches T through a variable, so each one is in the lang files by hand
    public static string? TextProblem(string? value, int max, string what, bool allowEmpty)
    {
        value ??= "";
        if (value.Trim().Length == 0)
            return allowEmpty ? null : F("{0} can't be empty.", T(what));
        if (value.Length > max)
            return N(max, "{1} can be up to {0} character.", "{1} can be up to {0} characters.", T(what));
        if (value.Any(c => c is '"' or ';' or '\\' || char.IsControl(c)))
            return F("{0} can't have quotes, semicolons, backslashes or line breaks.", T(what));
        return null;
    }

    public static bool Exists(string? name) => name != null && Commands.ContainsKey(name);


    public static string? Check(string name, StatusSnapshot status, Dictionary<string, string> args) =>
        Commands.TryGetValue(name, out var command) ? command.Check(status, args) : T("Unknown command.");

    private static string? WarmupProblem(StatusSnapshot s) =>
        !s.Warmup.Enabled ? T("Warmup is turned off in GameModeManager's config.") : s.Warmup.Unavailable;

    private static string? WarmupMode(StatusSnapshot s, Dictionary<string, string> a) =>
        s.Warmup.Modes.Contains(a.GetValueOrDefault("mode") ?? "") ? null : T("That warmup mode isn't on this server.");

    private static string? Has<T>(List<T> items, Dictionary<string, string> args, string key) where T : NamedItem =>
        args.TryGetValue(key, out var name) && items.Any(item => item.Name == name) ? null
            : Lang.T(key switch { "map" => "That map isn't on this server.", "mode" => "That mode isn't on this server.", _ => "That action isn't on this server." });
}

// Which admin flag each command needs: the one GameModeManager's in-game page (or the plugin's own command) asks for, so the
// panel gives nobody more than the game does
public static class CommandFlags
{
    // Every flag the command needs, usually one. A setting's follow-up (End round, Restart match) names the changed
    // settings: @css/cvar for those, and the Rounds page's own flag too, so an owner's stricter Actions.RoundsPermission
    // can't be skipped by adding settings
    public static IEnumerable<string> All(string name, StatusSnapshot s, Dictionary<string, string> a) =>
        name is "end_round" or "restart_match" && a.ContainsKey("settings") ? new[] { For(name, s, a), Flags.Cvar } : new[] { For(name, s, a) };

    public static string For(string name, StatusSnapshot s, Dictionary<string, string> a) => name switch
    {
        "change_mode" or "set_next_mode" or "random_mode" or "change_map" or "set_next_map" or "random_map" or "start_vote" => PanelPermissions.Need("maps"),
        "set_setting" => s.Settings.FirstOrDefault(x => x.Name == a.GetValueOrDefault("setting"))?.Flag ?? Flags.Cvar,
        "set_value" => s.ValueSettings.FirstOrDefault(x => x.Name == a.GetValueOrDefault("setting"))?.Flag ?? Flags.Cvar,
        "run_action" => s.Actions.FirstOrDefault(x => x.Name == a.GetValueOrDefault("action"))?.Flag ?? Flags.Cvar,
        "start_warmup" or "schedule_warmup" or "end_warmup" => PanelPermissions.Need("warmup"),
        // Saving it into GameModeManager.json changes the server's config file: @css/config, as a cfg change would
        "set_rotation" => a.GetValueOrDefault("save") == "true" ? "@css/config" : PanelPermissions.Need("rotation"),
        "set_hostname" or "set_teamname" => PanelPermissions.Need("server"),
        // The Rounds page's, a setting's follow-up included (All adds @css/cvar for its settings)
        "end_round" or "restart_match" or "pause" or "cancel_pause" or "unpause" or "timeout" or "replay_round" or "replay_last" or "restore_round" or "freeze" => s.Rounds.Flag,
        "matchzy" => PanelPermissions.Need("matchzy"),
        "console" => PanelPermissions.Need("console"),
        "plugin" => PanelPermissions.Need("plugins"),
        // This server's own lists (live players, CounterStrikeSharp's admins): the panel's areas, so they can be changed
        "query" when a.GetValueOrDefault("source") == "server" => a.GetValueOrDefault("list") == "players" ? PanelPermissions.Need("players") : PanelPermissions.Need("serveradmins"),
        "moderate" when a.GetValueOrDefault("source") == "server" => PanelPermissions.Need(a.GetValueOrDefault("action") == "message" ? "message" : "kick"),
        "query" => List(s, a)?.Flag ?? Flags.Root,
        "moderate" => List(s, a)?.Actions.FirstOrDefault(x => x.Id == a.GetValueOrDefault("action"))?.Flag ?? Flags.Root,
        _ => Flags.Root
    };

    private static DataList? List(StatusSnapshot s, Dictionary<string, string> a) =>
        s.Data?.FirstOrDefault(d => d.Id == a.GetValueOrDefault("source"))?.Lists.FirstOrDefault(l => l.Id == a.GetValueOrDefault("list"));
}

// GameModeManager's Panel.Allow (2.7.0+): the server owner's limit on what the panel may send there, on top of each admin's
// flags. The server's hello says which groups it takes; the panel turns the rest off on its pages (with the reason on
// hover) and refuses them before sending, as the server would. The groups and their commands are GameModeManager's
// (Panel/PanelAllow.cs). A server that says nothing (older than 2.7.0) takes everything.
public static class ServerAllow
{
    public const string All = "all";

    public static readonly IReadOnlyDictionary<string, string[]> Groups = new Dictionary<string, string[]>
    {
        ["maps"] = new[] { "change_mode", "set_next_mode", "random_mode", "change_map", "set_next_map", "random_map", "start_vote" },
        ["settings"] = new[] { "set_setting", "set_value" },
        ["actions"] = new[] { "run_action" },
        ["warmup"] = new[] { "start_warmup", "schedule_warmup", "end_warmup" },
        ["rounds"] = new[] { "pause", "cancel_pause", "unpause", "timeout", "replay_round", "replay_last", "restore_round", "freeze", "end_round", "restart_match" },
        ["rotation"] = new[] { "set_rotation" },
        ["matchzy"] = new[] { "matchzy" },
        ["server"] = new[] { "set_hostname", "set_teamname" },
        ["plugins"] = new[] { "plugin" },
        ["moderation"] = new[] { "moderate" },
        ["console"] = new[] { "console" },
        ["lists"] = new[] { "query" },
        ["skins"] = new[] { "skins", "skin_set" },
        ["store"] = new[] { "store", "store_do" }
    };

    private static readonly Dictionary<string, string> GroupOfCommand =
        Groups.SelectMany(group => group.Value.Select(command => (command, group.Key))).ToDictionary(pair => pair.command, pair => pair.Key);

    // The group a command is in, or null for one in none (whois)
    public static string? GroupOf(string command) => GroupOfCommand.GetValueOrDefault(command);

    // The groups a limited server takes, none for read only; null when it takes everything
    public static IReadOnlyList<string>? Limited(HelloMessage? hello) =>
        hello?.Allow is { } allow && !allow.Contains(All, StringComparer.OrdinalIgnoreCase) ? allow : null;

    // As GameModeManager decides: whois always (the panel's roles), any other command in no group only when nothing is limited
    public static bool Takes(HelloMessage? hello, string command) =>
        Limited(hello) is not { } groups || command == "whois" || (GroupOf(command) is string group && groups.Contains(group, StringComparer.OrdinalIgnoreCase));

    // Why a group's controls are off on this server, or null when it takes the group (or isn't connected: then they're off anyway)
    public static string? Refusal(ServerView? view, string group) =>
        Limited(view?.Connection?.Hello) is { } groups && !groups.Contains(group, StringComparer.OrdinalIgnoreCase) ? Said(group) : null;

    // The server's own words for it (GameModeManager's panel.not-allowed), in the viewer's language
    public static string Said(string group) => F("This server's Panel.Allow leaves out {0}.", group);

    // Around a section's controls: a fieldset that turns every one inside off, with the reason on hover, when the server
    // refuses the group; nothing when it takes it, so the page is as before
    public static IHtmlContent Open(string? refusal) => refusal == null ? HtmlString.Empty
        : new HtmlString($"<fieldset class=\"allow-off\" disabled title=\"{HtmlEncoder.Default.Encode(refusal)}\">");

    public static IHtmlContent Close(string? refusal) => refusal == null ? HtmlString.Empty : new HtmlString("</fieldset>");
}

public sealed class CommandService
{
    private readonly AgentRegistry _registry;
    private readonly AuditLog _audit;
    private readonly AccessService _access;
    private readonly Discord _discord;
    private readonly Notices _notices;
    private readonly Vips _vips;
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(user =>
        RateLimitPartition.GetFixedWindowLimiter(user, _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    public CommandService(AgentRegistry registry, AuditLog audit, AccessService access, Discord discord, Notices notices, Vips vips)
    {
        _vips = vips;
        _discord = discord;
        _notices = notices;
        _registry = registry;
        _audit = audit;
        _access = access;
    }

    // The refusal past their 30 a minute, by which a task on several servers knows it wasn't counted (TaskRunner)
    internal static string TooMany => T("Too many commands in a minute. Wait a moment.");

    // signIn: StepUp's proof of a fresh Steam sign-in, which the console, plugins and the admin lists need (SignInProblem).
    // counted false: part of something already counted against their 30 a minute, as an export's next pages, a page's other
    // lists, the rest of the rows ticked for one bulk action or a task's other servers
    public async Task<CommandResult> RunAsync(PanelUser user, string server, string name, Dictionary<string, string> args, StepUp.Proof? signIn = null, bool counted = true)
    {
        bool vip = name == "moderate" && args.GetValueOrDefault("source") == Vips.Source;
        Outcome outcome = vip ? await EveryVipServerAsync(user, server, args) : await TryRunAsync(user, server, name, args, signIn, counted);
        CommandResult result = outcome.Result;
        // One that went through had its lengths checked. A refused one may hold anything a form can, megabytes of it
        string Logged(string text) => result.Ok || text.Length <= 200 ? text : text[..200] + "…";
        string what = $"{Logged(name)} {string.Join(" ", args.Where(arg => arg.Key != "confirm").Select(arg => $"{arg.Key}={Logged(arg.Value)}"))}".Trim();
        // Reading a list isn't logged (every page and search would be); a refused read is, as a refused command is
        if (name != "query" || !result.Ok)
            _audit.Write(user.Audit, what, server, result.Ok, outcome.Logged);
        if (name != "query" && result.Ok)
        {
            // What's said to one player stays out of Discord; the audit log has it
            if (name != "moderate" || args.GetValueOrDefault("action") != "message")
                _discord.Action(user.Name, server, name, args);
            // A kick through the panel: the player hears about it in their bell (a kick in game leaves no record to read)
            if (name == "moderate" && args.GetValueOrDefault("action") == "kick" && args.GetValueOrDefault("steamid") is { } kicked)
                _notices.Add(kicked, "kick", "You were kicked from {0}.", server, "/profile");
            // Someone's admin rights or VIP changed: the panel asks their server again on their next click
            if (name == "moderate" && args.GetValueOrDefault("list") is "admins" or Vips.ListId && args.GetValueOrDefault("steamid") is { } changed)
                _access.Forget(changed);
        }
        return result;
    }

    // What the person reads, in their language, and what the audit log keeps, in English: the log reads the same whoever
    // wrote each line. A refusal is made twice from the same check (Refused, Refusal); the server's answer comes in English
    internal sealed record Outcome(CommandResult Result, string Logged);

    internal static Outcome Refused(Func<string> text) => new(new CommandResult(false, text()), Lang.English(text));

    // A check's refusal, or null when it passes. Checks are pure, so asking again in English gives the same refusal
    internal static Outcome? Refusal(Func<string?> check) =>
        check() is string shown ? new Outcome(new CommandResult(false, shown), Lang.English(() => check() ?? shown)) : null;

    private static Outcome Done(Func<string> text) => new(new CommandResult(true, text()), Lang.English(text));

    // English for the length of one call: an async method's change to Lang.Current ends with the method, so the caller keeps
    // the person's language
    private static async Task<CommandResult> InEnglishAsync(Func<Task<CommandResult>> work)
    {
        Lang.Current = "en";
        return await work();
    }

    // How long the other VIPCore servers get, all at once, after the chosen one answered: well inside Cloudflare's 100 s
    internal static TimeSpan EveryServerWait { get; set; } = TimeSpan.FromSeconds(20);

    // A VIP is a VIP on every server with VIPCore; what their group gives is each server's own (vip.json). The chosen server
    // goes first and decides whether it worked, then the others where this person may do the same, all at once, until
    // EveryServerWait. Where servers share their VIPs (one database and ServerId) this writes the same thing again, and tells
    // the one they're on.
    private async Task<Outcome> EveryVipServerAsync(PanelUser user, string server, Dictionary<string, string> args)
    {
        Outcome first = await TryRunAsync(user, server, "moderate", args);
        if (!first.Result.Ok)
            return first;
        var others = _registry.All().Where(v => !v.Name.Equals(server, StringComparison.OrdinalIgnoreCase) && user.CanUse(v.Name)
                && v.Status?.Data?.Any(d => d.Id == Vips.Source) == true).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(v => (v.Name, Sent: v.Online ? TryRunAsync(user, v.Name, "moderate", new Dictionary<string, string>(args), counted: false) : null)).ToList();
        Task all = Task.WhenAll(others.Select(o => o.Sent).OfType<Task<Outcome>>());
        await Task.WhenAny(all, Task.Delay(EveryServerWait));
        // Late or failed: missed. A failure after the deadline is still seen, so it isn't left unobserved
        _ = all.ContinueWith(done => done.Exception, TaskContinuationOptions.OnlyOnFaulted);
        var missed = others.Where(o => o.Sent is not { IsCompletedSuccessfully: true } || !o.Sent.Result.Result.Ok).Select(o => ServerNames.Label(o.Name)).ToList();
        return missed.Count == 0 ? Done(() => T("Sent to every server with VIPCore. Check the list in a moment."))
            : Done(() => F("Sent, but not to {0} (offline, or without that VIP group). Servers that share VIPs get it anyway.", string.Join(", ", missed)));
    }

    // Not counted: the same command again on another server, already counted once
    private async Task<Outcome> TryRunAsync(PanelUser user, string server, string name, Dictionary<string, string> args, StepUp.Proof? signIn = null, bool counted = true)
    {
        if (!user.CanUse(server))
            return Refused(() => T("You can't use this server."));
        if (!CommandCatalog.Exists(name))
            return Refused(() => T("Unknown command."));
        if (Refusal(() => SignInProblem(user, server, name, args, signIn)) is { } stale)
            return stale;
        if (args.GetValueOrDefault("source") == Vips.Source && !_vips.On)
            return Refused(() => T("VIP is off in Site settings."));

        using RateLimitLease? lease = counted ? _limiter.AttemptAcquire(user.SteamId) : null;
        if (lease is { IsAcquired: false })
            return Refused(() => TooMany);

        ServerView? view = _registry.Find(server);
        AgentConnection? connection = view?.Connection;
        StatusSnapshot? status = view?.Status;
        if (status == null || connection == null)
            return Refused(() => T("The server isn't connected."));
        // The server owner's limit (Panel.Allow), as its hello said: refused here, in the server's words, without asking it
        if (!ServerAllow.Takes(connection.Hello, name))
            return Refused(() => ServerAllow.Said(ServerAllow.GroupOf(name) ?? name));

        // The same flags the game would ask for, from this server's own admin list (panel admins have them all)
        Access access = await _access.ForAsync(user, server);
        if (CommandFlags.All(name, status, args).FirstOrDefault(f => !access.Has(f)) is string flag)
            return Refused(() => F("You need the {0} admin flag on {1} for that.", flag, server));

        if (Refusal(() => CommandCatalog.Check(name, status, args)) is { } refused)
            return refused;
        if (name == "moderate" && !access.PanelAdmin && await TargetProblemAsync(connection, user, access, args) is { } protectedTarget)
            return Refused(protectedTarget);

        // CS2-SimpleAdmin splits flags on commas only: with spaces between them it saves one flag that gives nothing, and
        // a GameModeManager before 2.7.0 passes them on as typed
        if (name == "moderate" && args.TryGetValue("flags", out string? flags))
            args["flags"] = string.Join(",", FlagList(flags));

        // GameModeManager answers in English, as do the link's own messages (asked in English here): kept so in the log, and
        // shown in the person's language where the panel has the line
        CommandResult answer = await InEnglishAsync(() => connection.RunAsync(name, args, user.SteamId, user.Name));
        string said = answer.Message ?? "";
        return new Outcome(answer with { Message = T(said) }, said);
    }

    // What hands out control of a server needs StepUp's proof that whoever sends it signed in through Steam within the hour:
    // a console line (full control), loading or unloading a plugin, and any change to the admins or groups lists (else an
    // old stolen session could make an account of its own an owner and keep it once the session ends). Checked here, where
    // every command passes, so no page can skip it. A scheduled task runs with nobody signed in: only console lines can be
    // scheduled, and their maker must still be a panel admin for that server (panel.json, read now). A chat line runs
    // nothing else, so it's exempt
    internal static string? SignInProblem(PanelUser user, string server, string name, Dictionary<string, string> args, StepUp.Proof? signIn)
    {
        bool console = name == "console";
        if (console ? CommandCatalog.IsChatLine(args.GetValueOrDefault("line") ?? "") : name != "plugin" && !(name == "moderate" && IsAdminList(args)))
            return null;
        if (signIn == null || signIn.SteamId != user.SteamId || (signIn.Scheduled && !console))
            return T(console ? "Not sent. Sign in again to use the console." : name == "plugin" ? "Not sent. Sign in again to load or unload plugins." : "Not sent. Sign in again to change admins.");
        return signIn.Scheduled && !user.IsServerAdmin(server) ? T("Only panel admins can schedule console commands.") : null;
    }

    // CounterStrikeSharp's and CS2-SimpleAdmin's admins and groups (the server's own lists carry SimpleAdmin's add and remove)
    internal static bool IsAdminList(Dictionary<string, string> args) => args.GetValueOrDefault("list") is "admins" or "groups";

    private static readonly HashSet<string> Punishments = new() { "ban", "mute", "gag", "silence", "warn", "kick" };
    private static readonly HashSet<string> Pardons = new() { "unban", "unmute", "ungag", "unsilence" };

    // The flags that are the console and everything else: only panel admins hand them out, to an admin or a group
    private static readonly string[] OwnerFlags = { Flags.Root, Flags.Rcon };

    // The game runs these as the server console, which no immunity stops, so it's checked here, as in game: nobody acts on an
    // admin with a higher immunity, and on the admin lists nobody gives more than they have (GrantProblem). And nobody lifts
    // their own punishment. Panel admins may do all of it (TryRunAsync doesn't ask)
    private static async Task<Func<string>?> TargetProblemAsync(AgentConnection connection, PanelUser user, Access access, Dictionary<string, string> args)
    {
        string action = args.GetValueOrDefault("action") ?? "", target = args.GetValueOrDefault("steamid") ?? "";
        if (Pardons.Contains(action) && target == user.SteamId)
            return () => T("You can't lift your own punishment. Another admin can.");
        if (IsAdminList(args))
        {
            IReadOnlyDictionary<string, AdminGroup>? groups = NamedGroups(args).Count > 0 ? await GroupsAsync(connection, user) : null;
            if (GrantProblem(access, args, groups) is { } problem)
                return problem;
        }
        else if (!Punishments.Contains(action))
            return null;
        if (target.Length == 0 || target == user.SteamId)
            return null;
        return ImmunityProblem(await AccessService.ImmunityAsync(connection, target, user), access);
    }

    // Acting on someone (a kick, a ban, changing or removing their admin rights): not an admin with a higher immunity.
    // theirs: null when their server couldn't say
    internal static Func<string>? ImmunityProblem(int? theirs, Access access) =>
        access.PanelAdmin ? null
        : theirs == null ? () => T("The server couldn't say whether they're an admin. Try again.")
        : theirs > access.Immunity ? () => T("They're an admin with a higher immunity than yours.")
        : null;

    // A group as the server has it: CounterStrikeSharp's, CS2-SimpleAdmin's included
    internal sealed record AdminGroup(int Immunity, string[] Flags);

    // What an admin-list change gives: never @css/root or @css/rcon (named, or through a #group that has them) and no
    // immunity above the sender's; and a group above the sender's immunity can't be changed or given. groups: the server's
    // groups by name, null when it couldn't say (asked only when the change names a group)
    internal static Func<string>? GrantProblem(Access access, Dictionary<string, string> args, IReadOnlyDictionary<string, AdminGroup>? groups)
    {
        if (access.PanelAdmin)
            return null;
        List<string> named = NamedGroups(args);
        if (FlagList(args.GetValueOrDefault("flags")).Any(IsOwnerFlag) || named.Any(g => groups?.GetValueOrDefault(g)?.Flags.Any(IsOwnerFlag) == true))
            return () => T("Only panel admins manage @css/root and @css/rcon.");
        if (int.TryParse(args.GetValueOrDefault("immunity"), out int immunity) && immunity > access.Immunity)
            return () => F("Immunity can be up to {0}, your own.", access.Immunity);
        if (named.Count > 0 && groups == null)
            return () => T("The server couldn't say what its groups give. Try again.");
        return named.Any(g => groups!.GetValueOrDefault(g)?.Immunity > access.Immunity) ? () => T("That group's immunity is higher than yours.") : null;
    }

    // The groups a change names: in its flags ("@css/kick #mod"), and the one added or removed (SimpleAdmin adds the #)
    internal static List<string> NamedGroups(Dictionary<string, string> args)
    {
        var named = FlagList(args.GetValueOrDefault("flags")).Where(f => f.StartsWith('#')).ToList();
        if (args.GetValueOrDefault("group")?.Trim() is { Length: > 0 } group)
            named.Add(group.StartsWith('#') ? group : "#" + group);
        return named;
    }

    private static string[] FlagList(string? flags) =>
        (flags ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsOwnerFlag(string flag) => OwnerFlags.Contains(flag, StringComparer.OrdinalIgnoreCase);

    // The server's admin groups with their immunity and flags (its own "groups" list, up to 8 pages); null when it can't say
    private static async Task<IReadOnlyDictionary<string, AdminGroup>?> GroupsAsync(AgentConnection connection, PanelUser asking)
    {
        var groups = new Dictionary<string, AdminGroup>(StringComparer.OrdinalIgnoreCase);
        for (int page = 1; page <= 8; page++)
        {
            CommandResult read = await connection.RunAsync("query", new() { ["source"] = "server", ["list"] = "groups", ["page"] = page.ToString() }, asking.SteamId, asking.Name);
            if (!read.Ok || read.Data == null)
                return null;
            foreach (var row in read.Data.Rows)
                if (row.GetValueOrDefault("group") is { Length: > 0 } name)
                    groups[name] = new AdminGroup(int.TryParse(row.GetValueOrDefault("immunity"), out int immunity) ? immunity : 0, FlagList(row.GetValueOrDefault("flags")));
            if (page * Math.Max(1, read.Data.PageSize) >= read.Data.Total)
                break;
        }
        return groups;
    }
}
