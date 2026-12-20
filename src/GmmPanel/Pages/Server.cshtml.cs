using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

public class ServerModel : PanelPage
{
    // The only form fields a command can carry
    private static readonly string[] ArgNames = { "mode", "map", "setting", "on", "value", "action", "round", "team", "kind", "key", "confirm", "line", "settings", "plugin" };

    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly CommandService _commands;

    public ServerModel(PanelStore store, AgentRegistry registry, CommandService commands)
    {
        _store = store;
        _registry = registry;
        _commands = commands;
    }

    [BindProperty(SupportsGet = true)]
    public string Name { get; set; } = "";

    // Null: Manage (the game: maps, modes, settings ...); "admin": the server itself (hostname, team names, plugins, console)
    [BindProperty(SupportsGet = true)]
    public string? Section { get; set; }

    public bool IsAdmin => Section == "admin";

    public string Address => $"/servers/{Uri.EscapeDataString(View.Name)}{(IsAdmin ? "/admin" : "")}";

    public ServerView View { get; private set; } = null!;

    // The viewer's admin flags on this server: which sections and rows the page shows
    public Access Access { get; private set; } = Access.Visitor;

    // Shown in the Console section's log
    public string ConsoleLine { get; private set; } = "";
    public CommandResult? ConsoleResult { get; private set; }
    public bool Fresh { get; private set; }   // Signed in through Steam within the hour: the console works (StepUp)

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is IActionResult refused)
            return refused;
        Selection.Set(HttpContext, View.Name);
        return Page();
    }

    // Polled every 5 seconds with the revision the page shows: 204 (htmx keeps the page) unless something changed
    public async Task<IActionResult> OnGetLiveAsync(string? rev)
    {
        if (await LoadAsync() is IActionResult refused)
            return refused;
        if (rev == Revision)
            return StatusCode(StatusCodes.Status204NoContent);
        return Partial("_ServerBody", this);
    }

    // What the body shows that can change: the server (its revision, which who's on doesn't move), the open reports and
    // appeals, what the viewer may do there and whether the console works for them
    public string Revision
    {
        get
        {
            Tickets tickets = HttpContext.RequestServices.GetRequiredService<Tickets>();
            return $"{View.Revision}-{tickets.Open("report")}-{tickets.Open("appeal")}-{(uint)Access.Stamp.GetHashCode():x}-{(Fresh ? 1 : 0)}";
        }
    }

    public async Task<IActionResult> OnPostCommandAsync(string command)
    {
        if (await LoadAsync() is IActionResult refused)
            return refused;

        var args = Args();
        var (from, to) = Change(command, args);
        CommandResult result = await _commands.RunAsync(Admin, View.Name, command, args);

        // The server sends its new status right after the answer; have the page fetch it. A setting change that needs a
        // restart or applies next round asks the same question GameModeManager's menus ask (panel.js shows it).
        var events = new Dictionary<string, object> { ["refresh"] = true };
        // Not after its own Undo, or when it already had that value: there's nothing to ask
        if (result.Ok && result.FollowUp != null && Request.Form["undo"] != "true" && (from == null || from != to))
            events["followup"] = new { result.FollowUp.Kind, result.FollowUp.Settings, result.FollowUp.CanReplay, result.FollowUp.CanEndRound, from, to, command, setting = args.GetValueOrDefault("setting") };
        Response.Headers["HX-Trigger"] = JsonSerializer.Serialize(events, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return Partial("_Toast", result);
    }

    // The Console section: one line to the server's own RCON, its output back into the log
    public async Task<IActionResult> OnPostConsoleAsync(string line)
    {
        if (await LoadAsync() is IActionResult refused)
            return refused;
        ConsoleLine = (line ?? "").Trim();
        ConsoleResult = Fresh ? await _commands.RunAsync(Admin, View.Name, "console", new Dictionary<string, string> { ["line"] = ConsoleLine })
            : new CommandResult(false, Lang.T("Not sent: sign in again to use the console."));
        return Partial("_ConsoleEntry", this);
    }

    // A setting's value before the command and after it, for the pop-up that follows; null when there's nothing to say
    private (string? From, string? To) Change(string command, Dictionary<string, string> args)
    {
        string? name = args.GetValueOrDefault("setting");
        return command switch
        {
            "set_setting" => (View.Status?.Settings.FirstOrDefault(s => s.Name == name)?.State is "On" or "Off" ? View.Status.Settings.First(s => s.Name == name).State : null,
                args.GetValueOrDefault("on") == "true" ? "On" : "Off"),
            "set_value" => (View.Status?.ValueSettings.FirstOrDefault(s => s.Name == name)?.Value, args.GetValueOrDefault("value")),
            _ => (null, null)
        };
    }

    private Dictionary<string, string> Args()
    {
        var args = new Dictionary<string, string>();
        foreach (string arg in ArgNames)
            if (Request.Form.TryGetValue(arg, out var value) && !string.IsNullOrEmpty(value))
                args[arg] = value.ToString();
        return args;
    }

    // The server, and what the viewer may do there: Manage needs one of GameModeManager's admin page flags, Admin one of
    // @css/cvar, @css/rcon or @css/root. Null when the page may be shown.
    private async Task<IActionResult?> LoadAsync()
    {
        ServerEntry? entry = _store.Current.Servers.FirstOrDefault(server => server.Name.Equals(Name, StringComparison.OrdinalIgnoreCase));
        if (entry == null || !Admin.CanUse(entry.Name))
            return NotFound();
        View = _registry.Get(entry.Name);
        Access = await AccessAsync(entry.Name);
        Fresh = await StepUp.FreshAsync(HttpContext);
        bool allowed = IsAdmin ? Access.CanAdminister : Access.CanManage;
        if (!allowed)
            return Access.CanManage || Access.CanAdminister ? LocalRedirect(PagePath(!IsAdmin)) : LocalRedirect("/denied");
        return null;
    }

    public string PagePath(bool admin) => $"/servers/{Uri.EscapeDataString(View.Name)}{(admin ? "/admin" : "")}";
}
