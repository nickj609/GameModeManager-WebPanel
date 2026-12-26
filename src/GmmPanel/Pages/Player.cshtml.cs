using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// One player, for staff: who they are (Steam picture, names, play time, where they are now), what to do about them (ban,
// mute, gag, warn through CS2-SimpleAdmin; kick on the server they're on), staff's private notes, their CS2-SimpleAdmin
// record, appeals and reports about them, and what they said lately. Each part needs its own flag, as on Moderate.
public class PlayerModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly CommandService _commands;
    private readonly History _history;
    private readonly Tickets _tickets;
    private readonly PlayerNotes _notes;
    private readonly SteamProfile _steam;
    private readonly AuditLog _audit;
    private readonly Offences _offences;

    public PlayerModel(PanelStore store, AgentRegistry registry, CommandService commands, History history, Tickets tickets, PlayerNotes notes, SteamProfile steam, AuditLog audit, Offences offences)
    {
        _store = store;
        _registry = registry;
        _commands = commands;
        _history = history;
        _tickets = tickets;
        _notes = notes;
        _steam = steam;
        _audit = audit;
        _offences = offences;
    }

    [BindProperty(SupportsGet = true)]
    public string SteamId { get; set; } = "";

    public string? Server { get; private set; }
    public History.PlayerRecord? Record { get; private set; }
    public (string Server, DateTimeOffset Since)? Online { get; private set; }
    public bool OnlyMine { get; private set; }     // The viewer is staff on some servers: the page keeps to those
    public string? Discord { get; private set; }   // The Discord username they set on My profile, to find them there
    public string? SteamName { get; private set; }   // Their Steam name when no server has seen them yet
    public long Played { get; private set; }
    public long PlayedThisWeek { get; private set; }

    // How many of a list's rows are still in force (ACTIVE bans, mutes, warnings)
    public int Active(string label) => Sanctions.FirstOrDefault(s => s.Label == label).Result?.Data?.Rows
        .Count(r => Format.InForce(r) || string.Equals(r.GetValueOrDefault("status"), "BANNED", StringComparison.OrdinalIgnoreCase)) ?? 0;   // Linked accounts: the banned ones
    public string? Avatar { get; private set; }
    public List<(string Label, CommandResult Result)> Sanctions { get; } = new();
    public List<Tickets.Ticket> About { get; private set; } = new();
    public List<History.ChatLine>? Chat { get; private set; }
    public List<PlayerNotes.Note> Notes { get; private set; } = new();
    public bool CanKick { get; private set; }
    public bool CanMessage { get; private set; }
    public string? ActRefused { get; private set; }   // Why the Act button is off: the server's Panel.Allow leaves out moderation
    public bool PanelAdmin => Admin.IsPanelAdmin;

    // What the viewer may do to this player through CS2-SimpleAdmin: its actions that take only a SteamID, a length and a
    // reason (ban, mute, gag, silence, warn), where their flag allows it
    public sealed record Act(string List, string Id, string Label, bool Minutes);
    public List<Act> Acts { get; } = new();
    public bool ServerOnline { get; private set; }   // The header's server is reporting: with none, the Act panel says why it's empty

    public static readonly (int Minutes, string Label)[] Lengths = { (60, "1 hour"), (1440, "1 day"), (10080, "1 week"), (43200, "30 days"), (0, "Permanent") };

    public async Task<IActionResult> OnGetAsync()
    {
        if (!CommandCatalog.IsSteamId(SteamId))
            return NotFound();
        Access? access = await LoadAsync();
        if (access == null)
            return LocalRedirect("/denied");

        // What the panel has kept about them (names, play time, country, Discord name) is for staff of a server they've been
        // on, and where they are now for that server's. Of anyone else: their SteamID, and what CS2-SimpleAdmin says
        Func<string, bool>? historyFrom = await ServersWithAsync(PanelPermissions.Need("history"));
        Record = _history.Player(SteamId) is { } seen && SeenOn(seen, historyFrom) ? seen : null;
        Online = OnlineOn(historyFrom);
        OnlyMine = historyFrom != null;
        Played = Record == null ? 0 : _history.Seconds(Record);
        PlayedThisWeek = Record == null ? 0 : _history.WeekSeconds(Record);
        Avatar = await _steam.AvatarAsync(SteamId);
        SteamName = _steam.KnownName(SteamId);
        Discord = Record == null && OnlyMine ? null : HttpContext.RequestServices.GetRequiredService<UserPrefs>().Discord(SteamId);
        // Notes written on those servers (and those from before notes kept a server), but not the ones about themselves
        Notes = SteamId == Admin.Self ? new() : _notes.For(SteamId).Where(n => historyFrom == null || n.Server.Length == 0 || historyFrom(n.Server)).ToList();
        // Their appeals (to the servers that issued the ban), reports and chat, only from servers where the viewer has that flag
        if (access.Has(PanelPermissions.Need("appeals")) || access.Has(PanelPermissions.Need("reports")))
        {
            Func<string, bool>? reportsFrom = await ServersWithAsync(PanelPermissions.Need("reports"));
            Func<string, bool>? appealsFrom = await ServersWithAsync(PanelPermissions.Need("appeals"));
            About = _tickets.By(SteamId).Where(t => t.Kind == "appeal"
                ? access.Has(PanelPermissions.Need("appeals")) && Tickets.Visible(t, appealsFrom, Admin.Self)
                : Tickets.Visible(t, reportsFrom, Admin.Self)).ToList();
        }
        if (access.Has(PanelPermissions.Need("chat")))
            Chat = _history.Chat(null, SteamId, "", 1, 20, await ServersWithAsync(PanelPermissions.Need("chat"))).Rows;
        if (Online is { } on)
        {
            Access there = await AccessAsync(on.Server);
            ServerView? where = _registry.Find(on.Server);
            CanKick = there.Has(PanelPermissions.Need("kick"));
            CanMessage = there.Has(PanelPermissions.Need("message")) && CommandCatalog.CanMessage(where);
            if ((CanKick || CanMessage) && ServerAllow.Refusal(where, "moderation") is string refused)
            {
                ActRefused ??= refused;
                CanKick = CanMessage = false;
            }
        }

        // CS2-SimpleAdmin's record, through the selected server, for the lists the viewer's flags allow
        ServerView? view = Server == null ? null : _registry.Find(Server);
        ServerOnline = view?.Status != null;
        var simpleAdmin = view?.Status?.Data?.FirstOrDefault(d => d.Id == "simpleadmin" && d.Available);
        // Asked for at once: one page, so one of the viewer's commands a minute (counted). A server that just hung is said not to
        // answer, in place of its lists
        if (simpleAdmin != null)
        {
            Task limit = Task.Delay(Waiting.Page);
            var lists = simpleAdmin.Lists.Where(l => (l.Id is "bans" or "mutes" or "warns" || l.Id == "linked" && FeatureOn("alts")) && access.Has(l.Flag)).ToList();
            var asked = lists.Select((list, n) => _commands.RunAsync(Admin, Server!, "query",
                list.Filters.Contains("all")   // Linked accounts have no filter
                    ? new() { ["source"] = "simpleadmin", ["list"] = list.Id, ["search"] = SteamId, ["filter"] = "all" }
                    : new() { ["source"] = "simpleadmin", ["list"] = list.Id, ["search"] = SteamId }, counted: n == 0)).ToList();
            foreach (var (list, answer) in lists.Zip(asked))
                Sanctions.Add((list.Label, await answer.Within(limit) ?? Waiting.Late));
        }
        RulePicks = Picks(RuleBook.Read(_store.Current.Rules), _offences.Counts(SteamId));
        return Page();
    }

    // The rules with punishments (RuleBook), to pick in Act: each fills what to do, how long for this player's next offence
    // for it (the panel's own record: Offences) and the reason. Pick: the Act choice, null when the viewer can't do it here
    public sealed record RulePick(int Number, string Label, string? Pick, int Minutes, string Reason, string Note);
    public List<RulePick> RulePicks { get; private set; } = new();

    public List<RulePick> Picks(List<RuleBook.Rule> rules, Dictionary<string, int> counts) => rules.Where(r => r.Steps.Count > 0).Select(rule =>
    {
        int earlier = counts.GetValueOrDefault(rule.Key);
        RuleBook.Step step = RuleBook.Next(rule, earlier)!;
        string? pick = step.Action == "kick" ? (CanKick ? "kick" : null) : Acts.FirstOrDefault(a => a.Id == step.Action) is { } act ? $"{act.List}:{act.Id}" : null;
        return new RulePick(rule.Number, RuleBook.Short(rule), pick, step.Minutes, RuleBook.Reason(rule, _store.Current.Site.Language), RuleBook.Note(step, earlier));
    }).ToList();

    // Ban, mute, gag, warn ...: through CS2-SimpleAdmin on the selected server (its database is shared); "kick" and "message" go
    // to the server they're on
    public async Task<IActionResult> OnPostActAsync(string? pick, int minutes, string? reason, string? text, string? rule)
    {
        if (!CommandCatalog.IsSteamId(SteamId) || await LoadAsync() == null)
            return Forbid();
        reason = (reason ?? "").Trim();
        // A rule picked (RuleBook): its lengths are allowed too, and what's done is recorded for its next offence
        RuleBook.Rule? broken = pick == "message" ? null : Offences.Pick(_store.Current, rule);
        string server = Server ?? "";
        CommandResult result;
        if (pick is "kick" or "message")
        {
            var args = new Dictionary<string, string> { ["source"] = "server", ["list"] = "players", ["action"] = pick, ["steamid"] = SteamId };
            if (pick == "message")
                args["text"] = (text ?? "").Trim();
            Online = OnlineOn(await ServersWithAsync(PanelPermissions.Need("history")));
            server = Online?.Server ?? "";
            result = Online is { } on
                ? await _commands.RunAsync(Admin, on.Server, "moderate", args)
                : new CommandResult(false, Lang.T("They aren't on a server now."));
        }
        else if (Acts.FirstOrDefault(a => $"{a.List}:{a.Id}" == pick) is { } act)
        {
            var args = new Dictionary<string, string> { ["source"] = "simpleadmin", ["list"] = act.List, ["action"] = act.Id, ["steamid"] = SteamId, ["reason"] = reason };
            if (!act.Minutes)
                minutes = -1;
            else if (!Lengths.Any(l => l.Minutes == minutes) && broken?.Steps.Any(s => s.Minutes == minutes) != true)
                minutes = 1440;
            if (act.Minutes)
                args["minutes"] = minutes.ToString();
            result = await _commands.RunAsync(Admin, Server!, "moderate", args);
        }
        else
            result = new CommandResult(false, Lang.T("Choose what to do."));
        if (result.Ok && broken != null && pick != null
            && !_offences.Add(SteamId, broken, pick == "kick" ? "kick" : pick[(pick.IndexOf(':') + 1)..], pick == "kick" ? -1 : minutes, Admin.SteamId, Admin.Name, server))
            result = DoneNotSaved;
        // A message changes nothing on the page: only its box is emptied (panel.js)
        if (result.Ok && pick == "message")
            Response.Headers["HX-Trigger"] = "messageSent";
        else if (result.Ok)
            Response.Headers["HX-Refresh"] = "true";
        return Partial("_Toast", result);
    }

    public async Task<IActionResult> OnPostNoteAsync(string? text)
    {
        if (!CommandCatalog.IsSteamId(SteamId) || await LoadAsync() == null)
            return Forbid();
        text = (text ?? "").Trim();
        if (text.Length is < 2 or > PlayerNotes.MaxText)
            return Partial("_Toast", new CommandResult(false, Lang.N(PlayerNotes.MaxText, "A note is 2 to {0} character.", "A note is 2 to {0} characters.")));
        _notes.Add(SteamId, Admin.SteamId, Admin.Name, text, Server ?? "");   // Kept with the server picked in the header: its staff read it
        _audit.Write(Admin.Audit, $"note added on {SteamId}", null, true, "");
        Response.Headers["HX-Refresh"] = "true";
        return Partial("_Toast", new CommandResult(true, Lang.T("Note saved.")));
    }

    public async Task<IActionResult> OnPostDeleteNoteAsync(string? id)
    {
        if (!CommandCatalog.IsSteamId(SteamId) || await LoadAsync() == null)
            return Forbid();
        string? problem = _notes.Delete(SteamId, id ?? "", Admin.SteamId, Admin.IsPanelAdmin);
        if (problem == null)
        {
            _audit.Write(Admin.Audit, $"note deleted on {SteamId}", null, true, "");
            Response.Headers["HX-Refresh"] = "true";
        }
        return Partial("_Toast", new CommandResult(problem == null, Lang.T(problem ?? "Note deleted.")));
    }

    protected override Task<IActionResult?> NotSavedAsync(string problem) => Task.FromResult<IActionResult?>(Partial("_Toast", new CommandResult(false, problem)));

    // Whether the player was ever on one of the servers whose history the viewer reads (null: every server). Of anyone else
    // the panel says nothing it has kept
    public static bool SeenOn(History.PlayerRecord? record, Func<string, bool>? servers) => record != null && (servers == null || record.Servers.Any(servers));

    private (string Server, DateTimeOffset Since)? OnlineOn(Func<string, bool>? servers) =>
        _history.OnlineNow(SteamId) is { } on && (servers == null || servers(on.Server)) ? on : null;

    // The viewer's rights here (player history's flag), and what CS2-SimpleAdmin offers them; null when they may not look
    private async Task<Access?> LoadAsync()
    {
        Server = Selection.Get(HttpContext, Admin, _store);
        Access access = await AccessAsync(Server);
        if (!access.Has(PanelPermissions.Need("history")))
            return null;
        ServerView? view = Server == null ? null : _registry.Find(Server);
        ServerOnline = view?.Status != null;
        var simpleAdmin = view?.Status?.Data?.FirstOrDefault(d => d.Id == "simpleadmin" && d.Available);
        foreach (DataList list in simpleAdmin?.Lists.Where(l => l.Id is "bans" or "mutes" or "warns") ?? Enumerable.Empty<DataList>())
            foreach (DataAction action in list.Actions.Where(a => !a.Row && a.Fields.Contains("steamid") && a.Fields.All(f => f is "steamid" or "minutes" or "reason") && access.Has(a.Flag)))
                Acts.Add(new Act(list.Id, action.Id, action.Label, action.Fields.Contains("minutes")));
        // A server whose Panel.Allow leaves out moderation refuses them: the Act button is off and says so
        if (Acts.Count > 0 && ServerAllow.Refusal(view, "moderation") is string refused)
        {
            ActRefused = refused;
            Acts.Clear();
        }
        return access;
    }
}
