using GmmPanel.Agents;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// Report a player: anyone signed in, from the account menu or a server's page. Staff answer under Moderate; the person
// sees it on My profile. A refused one shows again as it was typed, the problem beside its field (and in the banner at the
// top, which takes the focus so a screen reader says it), as NN/g and GOV.UK's forms do.
[EnableRateLimiting("public")]
public class ReportModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly Tickets _tickets;
    private readonly History _history;
    private readonly Discord _discord;
    private readonly AuditLog _audit;

    public ReportModel(PanelStore store, AgentRegistry registry, Tickets tickets, History history, Discord discord, AuditLog audit)
    {
        _store = store;
        _registry = registry;
        _tickets = tickets;
        _history = history;
        _discord = discord;
        _audit = audit;
    }

    // Who can be reported: everyone on a server now (from its roster), by server
    public List<(string Server, List<(string SteamId, string Name)> Players)> Reportable { get; } = new();

    [BindProperty(SupportsGet = true)]
    public string? Server { get; set; }

    // From a player's profile ("Report" there): their SteamID64, filled in
    [BindProperty(SupportsGet = true, Name = "steamId")]
    public string? Target { get; set; }

    // What was typed and picked, shown again when it's refused. Player: a listed one ("<steamid>|<server>", Pick), "other"
    // (Not listed: the SteamID64 and Server fields), or "" (nothing picked yet)
    public string Player { get; private set; } = "";
    public string Reason { get; private set; } = "";
    public string Text { get; private set; } = "";
    public string Evidence { get; private set; } = "";

    public string? Problem { get; private set; }
    // The field it's about (server, player, reason, text, evidence), or null for the whole report (5 in a day)
    public string? ProblemField { get; private set; }
    public bool HasRules => _store.Current.Rules.Length > 0 && Features.On(_store.Current, "rules");

    // Player reports switched off (Site settings, Features): the page isn't there
    public IActionResult OnGet()
    {
        if (!Features.On(_store.Current, "reports"))
            return NotFound();
        Load();
        // From a profile's Report: that player, picked, when a server has them on now; else Not listed, their SteamID64 filled in
        if (CommandCatalog.IsSteamId(Target ?? ""))
            Player = Reportable.FirstOrDefault(r => r.Players.Any(p => p.SteamId == Target)) is { Server: { } on } ? Pick(Target!, on) : "other";
        return Page();
    }

    // A listed player's choice: who, and the server they're on, so the report keeps it even if they leave before it's sent
    public static string Pick(string steamId, string server) => $"{steamId}|{server}";

    // The picked player's name when they've left the list since: the one the servers saw, else their SteamID
    public string PickedName => _history.Player(Player.Split('|')[0])?.Name is { Length: > 0 } name ? name : Player.Split('|')[0];

    public IActionResult OnPost(string? player, string? steamId, string? reason, string? text, string? evidence)
    {
        if (!Features.On(_store.Current, "reports"))
            return NotFound();
        Load();
        Player = (player ?? "").Trim();
        Reason = reason ?? "";
        Text = text = (text ?? "").Trim();
        Evidence = (evidence ?? "").Trim();
        string? link = Tickets.EvidenceLink(evidence);
        // A listed player names their server; Not listed (or nobody on, so no list) takes the SteamID64 and Server fields
        bool picked = Player != "other" && Player.Contains('|');
        string target = picked ? Player.Split('|', 2)[0] : (steamId ?? "").Trim();
        string server = picked ? Player.Split('|', 2)[1] : (Server ?? "").Trim();
        if (!picked && Player.Length == 0 && Reportable.Any(r => r.Players.Count > 0))
            Refuse("player", "Choose a player.");
        else if (!_store.Current.Servers.Any(s => s.Name.Equals(server, StringComparison.OrdinalIgnoreCase)))
            Refuse(picked ? "player" : "server", "Choose the server it happened on.");
        else if (!CommandCatalog.IsSteamId(target))
            Refuse("player", "Pick a player, or enter their SteamID64 (17 digits, starting 7656119).");
        else if (target == Admin.SteamId)
            Refuse("player", "You can't report yourself.");
        // Only someone a server has seen (on now, or in the player history): a made-up SteamID never lands with staff
        else if (_history.Player(target) == null && !Reportable.Any(r => r.Players.Any(p => p.SteamId == target)))
            Refuse("player", "That player hasn't been on any of our servers, so there's nothing to report. Pick someone from the list.");
        else if (!Tickets.Reasons.Contains(reason))
            Refuse("reason", "Choose a reason.");
        else if (text.Length is < 10 or > Tickets.MaxText)
            Refuse("text", Lang.N(Tickets.MaxText, "Say what happened, in 10 to {0} character.", "Say what happened, in 10 to {0} characters."));
        else if (link == null)
            Refuse("evidence", "Evidence must be a link starting https:// or http://.");
        if (Problem != null)
            return Page();

        string name = _history.Player(target)?.Name
            ?? Reportable.SelectMany(r => r.Players).FirstOrDefault(p => p.SteamId == target).Name ?? "";
        // Whether they're on that server right now, kept with the report (the history can't tell afterwards)
        bool wasOn = Reportable.Any(r => r.Server.Equals(server, StringComparison.OrdinalIgnoreCase) && r.Players.Any(p => p.SteamId == target));
        if (_tickets.Add(new Tickets.Ticket { Kind = "report", Server = server, SteamId = Admin.SteamId, Name = Admin.Name, TargetSteamId = target, TargetName = name, Text = text, Reason = reason!, TargetWasOn = wasOn, Evidence = link! }) is string refused)
        {
            Refuse(null, refused);
            return Page();
        }
        _audit.Write(Admin.Audit, $"report sent about {target}", server, true, "");
        _discord.Ticket("New player report", Admin.Name, Admin.SteamId, text, server, name.Length > 0 ? name : target, target, Tickets.ReasonLabel(reason!), link);
        TempData["Sent"] = "Report sent. You'll see staff's answer here.";
        return Redirect("/profile?tab=tickets");
    }

    protected override Task<IActionResult?> NotSavedAsync(string problem)
    {
        Refuse(null, problem);
        return Task.FromResult<IActionResult?>(Page());
    }

    private void Refuse(string? field, string problem)
    {
        ProblemField = field;
        Problem = problem;
    }

    // For a field: whether the problem is about it, and the id of the words that say so (aria-describedby)
    public bool Wrong(string field) => Problem != null && ProblemField == field;
    public string? ErrorFor(string field) => Wrong(field) ? "report-error" : null;

    // The SteamID64 box: what they typed, when it's sent back; from a profile's link, only a real SteamID64
    public string SteamIdShown => HttpMethods.IsPost(Request.Method) ? (Target ?? "").Trim() : CommandCatalog.IsSteamId(Target ?? "") ? Target! : "";

    private void Load()
    {
        foreach (ServerEntry server in _store.Current.Servers.Where(s => Admin.CanUse(s.Name)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var roster = _registry.Find(server.Name) is { Online: true, Status.Roster: { } players }
                ? players.Where(p => p.SteamId != Admin.SteamId).Select(p => (p.SteamId, p.Name)).ToList()
                : new();
            Reportable.Add((server.Name, roster));
        }
    }
}
