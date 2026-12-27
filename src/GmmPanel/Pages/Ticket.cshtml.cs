using System.Text.Encodings.Web;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// One appeal or report, for staff: what was said, by whom, who answered it, staff's comments (open or answered), and the
// answer: for a report, ban, mute, gag, silence or warn through CS2-SimpleAdmin (or close it); for an appeal, accept (it
// unbans through CS2-SimpleAdmin first) or reject. A comment can be shown to the writer, on their profile and their bell.
// The same view is Moderate's side panel (?handler=Pane, no layout): its forms send pane=true, and an answer then refreshes the
// panel and the list (HX-Trigger ticketChanged, refreshList) instead of reloading the page.
public class TicketModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly CommandService _commands;
    private readonly Tickets _tickets;
    private readonly SteamProfile _steam;
    private readonly Notices _notices;
    private readonly AuditLog _audit;
    private readonly History _history;

    public TicketModel(PanelStore store, AgentRegistry registry, CommandService commands, Tickets tickets, SteamProfile steam, Notices notices, AuditLog audit, History history)
    {
        _history = history;
        _store = store;
        _registry = registry;
        _commands = commands;
        _tickets = tickets;
        _steam = steam;
        _notices = notices;
        _audit = audit;
    }

    [BindProperty(SupportsGet = true)]
    public string Id { get; set; } = "";

    public Tickets.Ticket Ticket { get; private set; } = new();
    public string? Server { get; private set; }
    public string? TargetAvatar { get; private set; }
    public string? WriterAvatar { get; private set; }
    public bool Report => Ticket.Kind == "report";
    public bool Open => Ticket.Status == "OPEN";

    // Moderate's side panel: the ticket without the page around it
    public bool Pane { get; private set; }

    // A report's answers: CS2-SimpleAdmin's actions that take a SteamID, a length and a reason, where the flags allow
    public List<PlayerModel.Act> Acts { get; } = new();

    // Context for a report: what they said on that server just before it was sent (oldest first), their other reports,
    // and where they are now if Kick is allowed there
    public List<History.ChatLine> ChatBefore { get; private set; } = new();
    public List<Tickets.Ticket> Others { get; private set; } = new();
    public string? KickOn { get; private set; }

    // An appeal's ban, from CS2-SimpleAdmin: what was given, for what, by whom and until when. Null when the viewer may not read
    // bans there, or the server doesn't say
    public Dictionary<string, string?>? Ban { get; private set; }

    // Where the player it's about is now, as every player card shows it: the server they're on, else when they were last on
    public (string Server, DateTimeOffset Since)? TargetOnline { get; private set; }
    public DateTimeOffset? TargetLastSeen { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
            return LocalRedirect("/denied");
        await LoadMoreAsync();
        return Page();
    }

    // The side panel: one it can't show says so in its place
    public async Task<IActionResult> OnGetPaneAsync()
    {
        Pane = true;
        if (!await LoadAsync())
            return Content($"<p class=\"empty peek-empty\">{HtmlEncoder.Default.Encode(T("You can't open this one."))}</p>", "text/html");
        await LoadMoreAsync();
        return Page();
    }

    // What the page shows besides the ticket: who it's about now, and for a report their chat and other reports
    private async Task LoadMoreAsync()
    {
        Task<Dictionary<string, string?>?> ban = Report ? Task.FromResult<Dictionary<string, string?>?>(null) : BanAsync();
        Task limit = Task.Delay(Waiting.Page);   // A server that doesn't answer doesn't hold up the rest of the page
        TargetAvatar = CommandCatalog.IsSteamId(Ticket.TargetSteamId) ? await _steam.AvatarAsync(Ticket.TargetSteamId) : null;
        // Only what they may read on the player's own page (Player.cshtml.cs): of servers where they have the history flag
        Func<string, bool>? historyFrom = await ServersWithAsync(PanelPermissions.Need("history"));
        TargetOnline = _history.OnlineNow(Ticket.TargetSteamId) is { } on && (historyFrom == null || historyFrom(on.Server)) ? on : null;
        TargetLastSeen = _history.Player(Ticket.TargetSteamId) is { } seen && PlayerModel.SeenOn(seen, historyFrom) ? seen.LastSeen : null;
        WriterAvatar = Report && CommandCatalog.IsSteamId(Ticket.SteamId) ? _steam.KnownAvatar(Ticket.SteamId) : null;
        if (Report)
        {
            ChatBefore = _history.Chat(Ticket.Server, Ticket.TargetSteamId, "", 1, 200).Rows
                .Where(l => l.At <= Ticket.Created.AddMinutes(1)).Take(10).Reverse().ToList();
            Others = _tickets.ReportsAbout(Ticket.TargetSteamId, Ticket.Id, await ServersWithAsync(PanelPermissions.Need("reports")));
        }
        Ban = await ban.Within(limit);
    }

    // The ban in force while the appeal is open; else the last one given before it was sent
    private async Task<Dictionary<string, string?>?> BanAsync()
    {
        if (Server == null || !CommandCatalog.IsSteamId(Ticket.TargetSteamId)
            || _registry.Find(Server)?.Status?.Data?.FirstOrDefault(d => d.Id == "simpleadmin" && d.Available)?.Lists.FirstOrDefault(l => l.Id == "bans") is not { } list
            || !(await AccessAsync(Server)).Has(list.Flag))
            return null;
        CommandResult result = await _commands.RunAsync(Admin, Server, "query", new() { ["source"] = "simpleadmin", ["list"] = "bans", ["search"] = Ticket.TargetSteamId, ["filter"] = "all" });
        var bans = result.Data?.Rows.Where(row => row.GetValueOrDefault("steamid") == Ticket.TargetSteamId).ToList() ?? new();   // Newest first
        return (Open ? bans.FirstOrDefault(Format.InForce) : null)
            ?? bans.FirstOrDefault(row => string.CompareOrdinal(row.GetValueOrDefault("created"), Ticket.Created.UtcDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)) <= 0);
    }

    // The punishment's reason when staff leave it empty: what it was reported for, in the site's language. Never the
    // report's text: a reason is public, and what a player wrote to the staff isn't
    public string DefaultReason => Lang.In(_store.Current.Site.Language, () => T(Tickets.ReasonLabel(Ticket.Reason) is { Length: > 0 } label ? label : "Other"));

    public async Task<IActionResult> OnPostAnswerAsync(string? pick, int minutes, string? reason, string? comment, bool show, bool others, bool pane)
    {
        if (!await LoadAsync())
            return Forbid();
        if (!Open)
            return Toast(false, T("Someone already answered it."));
        comment = (comment ?? "").Trim();
        if (comment.Length > Tickets.MaxComment)
            return Toast(false, N(Tickets.MaxComment, "A comment is up to {0} character.", "A comment is up to {0} characters."));
        string who = Ticket.TargetName.Length > 0 ? Ticket.TargetName : Ticket.TargetSteamId;
        string status;
        string done;
        string outcome = "", outcomeServer = "";
        int? outcomeMinutes = null;
        using IDisposable? hold = _tickets.Answering(Ticket.Id);
        // Read again: someone else's answer may have finished between this page's read and the hold, and theirs punished already
        if (hold == null || _tickets.Find(Ticket.Id) is not { Status: "OPEN" })
            return Toast(false, T("Someone already answered it."));

        if (Report && pick == "kick")
        {
            if (KickOn == null)
                return Toast(false, F("{0} isn't on a server you can kick on.", who));
            CommandResult kicked = await _commands.RunAsync(Admin, KickOn, "moderate", new() { ["source"] = "server", ["list"] = "players", ["action"] = "kick", ["steamid"] = Ticket.TargetSteamId });
            if (!kicked.Ok)
                return Partial("_Toast", kicked);
            status = "CLOSED";
            done = F("Kicked {0} from {1}. The report is closed.", who, ServerNames.Label(KickOn));
            outcome = "kick";
            outcomeServer = KickOn;
            _audit.Write(Admin.Audit, $"report {Ticket.Id} kick ({Ticket.TargetName} {Ticket.TargetSteamId})", KickOn, true, "");
        }
        else if (Report && pick != "close")
        {
            if (Acts.FirstOrDefault(a => $"{a.List}:{a.Id}" == pick) is not { } act || Server == null)
                return Toast(false, T("Choose what to do."));
            reason = (reason ?? "").Trim();
            if (reason.Length == 0)
                reason = DefaultReason;
            if (reason.Length > 120)
                reason = reason[..117] + "...";
            var args = new Dictionary<string, string> { ["source"] = "simpleadmin", ["list"] = act.List, ["action"] = act.Id, ["steamid"] = Ticket.TargetSteamId, ["reason"] = reason };
            if (act.Minutes)
                args["minutes"] = PlayerModel.Lengths.Any(l => l.Minutes == minutes) ? minutes.ToString() : "1440";
            CommandResult result = await _commands.RunAsync(Admin, Server, "moderate", args);
            if (!result.Ok)
                return Partial("_Toast", result);
            status = "CLOSED";
            done = F("{0} for {1}. The report is closed.", T(act.Label), who);
            outcome = act.Label;
            outcomeMinutes = act.Minutes ? int.Parse(args["minutes"]) : null;
            _audit.Write(Admin.Audit, $"report {Ticket.Id} {act.Id} ({Ticket.TargetName} {Ticket.TargetSteamId})", Server, true, "");
        }
        else if (Report)
        {
            status = "CLOSED";
            done = T("Report closed.");
            outcome = "close";
            _audit.Write(Admin.Audit, $"report {Ticket.Id} closed ({Ticket.TargetName} {Ticket.TargetSteamId})", Server, true, "");
        }
        else if (pick == "accept")
        {
            if (Server == null)
                return Toast(false, T("Choose a server in the header first."));
            CommandResult unban = await _commands.RunAsync(Admin, Server, "moderate",
                new() { ["source"] = "simpleadmin", ["list"] = "bans", ["action"] = "unban", ["steamid"] = Ticket.TargetSteamId });
            if (!unban.Ok)
                return Partial("_Toast", unban);
            status = "ACCEPTED";
            done = F("Appeal accepted. {0} is unbanned.", who);
            _audit.Write(Admin.Audit, $"appeal {Ticket.Id} accepted ({Ticket.TargetName} {Ticket.TargetSteamId})", Server, true, "");
        }
        else if (pick == "reject")
        {
            status = "REJECTED";
            done = T("Appeal rejected. They see it on their profile.");
            _audit.Write(Admin.Audit, $"appeal {Ticket.Id} rejected ({Ticket.TargetName} {Ticket.TargetSteamId})", Server, true, "");
        }
        else
            return Toast(false, T("Choose what to do."));

        try
        {
            if (comment.Length > 0)
                _tickets.AddComment(Ticket.Id, new Tickets.Comment(Admin.Name, Admin.SteamId, DateTimeOffset.UtcNow, comment, show), answer: true);
            if (!_tickets.SetStatus(Ticket.Id, status, Admin.Name, Admin.SteamId, outcome, outcomeMinutes, outcomeServer))
                return Toast(false, T("Someone already answered it."));
            // The same answer for their other open reports, when asked
            if (Report && others)
            {
                int closed = _tickets.CloseOthers(Ticket.TargetSteamId, Ticket.Id, Admin.Name, Admin.SteamId, $"Closed with the report from {(Ticket.Name.Length > 0 ? Ticket.Name : Ticket.SteamId)} ({Ticket.Id}).",
                    await ServersWithAsync(PanelPermissions.Need("reports")));
                if (closed > 0)
                    done += " " + N(closed, "{0} other report on them is closed too.", "{0} other reports on them are closed too.");
            }
        }
        // The server has carried it out: an error here would have it sent again. Close and Reject only change what the panel
        // keeps, so for those it is one
        catch (Exception error) when (pick is not ("close" or "reject") && error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Changed(pane);
            return Partial("_Toast", DoneNotSaved);
        }
        Changed(pane);
        return Toast(true, done);
    }

    public async Task<IActionResult> OnPostCommentAsync(string? text, bool show, bool pane)
    {
        if (!await LoadAsync())
            return Forbid();
        text = (text ?? "").Trim();
        if (text.Length is < 2 or > Tickets.MaxComment)
            return Toast(false, N(Tickets.MaxComment, "A comment is 2 to {0} character.", "A comment is 2 to {0} characters."));
        if (!_tickets.AddComment(Ticket.Id, new Tickets.Comment(Admin.Name, Admin.SteamId, DateTimeOffset.UtcNow, text, show)))
            return Toast(false, T("That one has 50 comments already."));
        // The writer hears about a reply they can see
        if (show && Ticket.SteamId != Admin.SteamId)
            _notices.Add(Ticket.SteamId, "ticket", Report ? "Staff replied to your report." : "Staff replied to your appeal.", "", "/profile?tab=tickets");
        _audit.Write(Admin.Audit, $"{Ticket.Kind} {Ticket.Id} comment{(show ? " (shown to the writer)" : "")}", null, true, "");
        Changed(pane);
        return Toast(true, T("Comment saved."));
    }

    // Claim it, so other staff see who has it (the lists, the bell), or unclaim it. Quiet: the Answer pop-up opening on one
    // nobody has, and closing without sending (no toast, no reload)
    public async Task<IActionResult> OnPostClaimAsync(bool claim, bool quiet, bool pane)
    {
        if (!await LoadAsync())
            return Forbid();
        if (!_tickets.Claim(Ticket.Id, Admin.Name, Admin.SteamId, claim))
            return Toast(false, Open ? F("{0} has claimed it.", Ticket.ClaimedBy) : T("Someone already answered it."));
        if (quiet)
            return new EmptyResult();
        Changed(pane);
        return Toast(true, claim ? T("Claimed. Other staff see it's yours.") : T("Unclaimed."));
    }

    private PartialViewResult Toast(bool ok, string message) => Partial("_Toast", new CommandResult(ok, message));

    // After a change: the page reloads; the side panel reloads itself and Moderate's open list (staff.js, panel.js)
    private void Changed(bool pane)
    {
        if (pane)
            Response.Headers["HX-Trigger"] = JsonSerializer.Serialize(new { ticketChanged = Ticket.Id, refreshList = true });
        else
            Response.Headers["HX-Refresh"] = "true";
    }

    // The ticket and the viewer's rights: the appeals or reports flag on the server picked in the header
    private async Task<bool> LoadAsync()
    {
        if (_tickets.Find(Id) is not { } ticket)
            return false;
        Ticket = ticket;
        // A report is about one server: the viewer's rights there decide (staff on another server don't read it). An appeal
        // is about the servers that issued the ban: the first of those where the viewer may answer appeals; one naming none
        // (before 2.7.0, or a ban from a server not on this panel) goes by the server picked in the header
        bool ownServer = Report && _store.Current.Servers.Any(s => s.Name.Equals(ticket.Server, StringComparison.OrdinalIgnoreCase));
        Server = ownServer ? ticket.Server : Selection.Get(HttpContext, Admin, _store);
        if (ownServer && !Admin.CanUse(ticket.Server))
            return false;
        // About a server that's no longer on the panel: no list shows it to staff, so its address doesn't either
        if (Report && !ownServer && !Admin.IsPanelAdmin)
            return false;
        if (!Report && ticket.Servers.Count > 0)
        {
            Server = null;
            foreach (string issuer in ticket.Servers.Where(Admin.CanUse))
                if ((await AccessAsync(issuer)).Has(PanelPermissions.Need("appeals")))
                {
                    Server = issuer;
                    break;
                }
            if (Server == null)
                return false;
        }
        // Nobody handles one about themselves, or their own appeal: other staff do (panel admins have nobody above them)
        if (Ticket.TargetSteamId == Admin.SteamId && !Admin.IsPanelAdmin)
            return false;
        Access access = await AccessAsync(Server);
        if (!access.Has(PanelPermissions.Need(Report ? "reports" : "appeals")))
            return false;
        if (Report && Server != null && _registry.Find(Server)?.Status?.Data?.FirstOrDefault(d => d.Id == "simpleadmin" && d.Available) is { } simpleAdmin)
            foreach (DataList list in simpleAdmin.Lists.Where(l => l.Id is "bans" or "mutes" or "warns"))
                foreach (DataAction action in list.Actions.Where(a => !a.Row && a.Fields.Contains("steamid") && a.Fields.All(f => f is "steamid" or "minutes" or "reason") && access.Has(a.Flag)))
                    Acts.Add(new PlayerModel.Act(list.Id, action.Id, action.Label, action.Fields.Contains("minutes")));
        // Kick: where they are now, if the viewer may kick there
        if (Report && _history.OnlineNow(ticket.TargetSteamId) is { } on && Admin.CanUse(on.Server) && (await AccessAsync(on.Server)).Has(PanelPermissions.Need("kick")))
            KickOn = on.Server;
        return true;
    }
}
