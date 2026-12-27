using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

public class ServerModel : PanelPage
{
    // The only form fields a command can carry (a console line goes through OnPostConsoleAsync)
    private static readonly string[] ArgNames = { "mode", "map", "setting", "on", "value", "action", "round", "team", "kind", "key", "confirm", "settings", "plugin" };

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

    // What the body shows that can change: the server (its revision, which who's on doesn't move), this server's open
    // reports and appeals (as _ServerBody counts them), what the viewer may do there and whether the console works for them,
    // and while it's offline, the minute (the status line says for how long)
    public string Revision
    {
        get
        {
            Tickets tickets = HttpContext.RequestServices.GetRequiredService<Tickets>();
            bool Here(string server) => server.Equals(View.Name, StringComparison.OrdinalIgnoreCase);
            long offline = !View.Online && View.OfflineSince is { } since ? (long)(DateTimeOffset.UtcNow - since).TotalMinutes : -1;
            return $"{View.Revision}-{tickets.Open("report", Here, Admin.Self)}-{tickets.Open("appeal", Here, Admin.Self)}-{(uint)Access.Stamp.GetHashCode():x}-{(Fresh ? 1 : 0)}-{offline}";
        }
    }

    public async Task<IActionResult> OnPostCommandAsync(string command)
    {
        // The console only through its own handler, which asks for the fresh sign-in
        if (command == "console")
            return BadRequest();
        if (await LoadAsync() is IActionResult refused)
            return refused;

        var args = Args();
        var (from, to) = Change(command, args);
        // Loading and unloading plugins needs StepUp's proof of a Steam sign-in from the last hour (CommandService checks it)
        CommandResult result = await _commands.RunAsync(Admin, View.Name, command, args, await StepUp.Proof.OfAsync(HttpContext));

        // The server sends its new status right after the answer; have the page fetch it. A setting change that needs a
        // restart or applies next round asks the same question GameModeManager's menus ask (panel.js shows it).
        var events = new Dictionary<string, object> { ["refresh"] = true };
        // Not after its own Undo, or when it already had that value: there's nothing to ask
        if (result.Ok && result.FollowUp != null && Request.Form["undo"] != "true" && (from == null || from != to))
        {
            // Only the answers this person may give (the Rounds page's flag, and @css/cvar for the settings) and the server's
            // Panel.Allow takes: it refuses the others, so they aren't offered
            var named = new Dictionary<string, string> { ["settings"] = result.FollowUp.Settings };
            bool May(string name, Dictionary<string, string> a) => View.Status is { } s && CommandFlags.All(name, s, a).All(Access.Has)
                && ServerAllow.Takes(View.Connection?.Hello, name);
            events["followup"] = new
            {
                result.FollowUp.Kind, result.FollowUp.Settings, result.FollowUp.CanReplay, result.FollowUp.CanEndRound, from, to, command,
                setting = args.GetValueOrDefault("setting"),
                mayReplay = May("replay_round", new()), mayEnd = May("end_round", named), mayRestart = May("restart_match", named)
            };
        }
        Response.Headers["HX-Trigger"] = JsonSerializer.Serialize(events, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return Partial("_Toast", result);
    }

    // The Console section: one line to the server's own RCON, its output back into the log
    public async Task<IActionResult> OnPostConsoleAsync(string line)
    {
        if (await LoadAsync() is IActionResult refused)
            return refused;
        ConsoleLine = (line ?? "").Trim();
        // CommandService sends a console line only with StepUp's proof of a Steam sign-in from the last hour
        StepUp.Proof? signIn = await StepUp.Proof.OfAsync(HttpContext);
        ConsoleResult = signIn != null ? await _commands.RunAsync(Admin, View.Name, "console", new Dictionary<string, string> { ["line"] = ConsoleLine }, signIn)
            : new CommandResult(false, Lang.T("Not sent. Sign in again to use the console."));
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
        if (allowed)
            return null;
        if (!Access.CanManage && !Access.CanAdminister)
            return LocalRedirect("/denied");
        // Only the other page now. A part (the 5-second refresh) would put that whole page inside this one: the browser goes there
        if (!Request.Headers.ContainsKey("HX-Request"))
            return LocalRedirect(PagePath(!IsAdmin));
        Response.Headers["HX-Redirect"] = PagePath(!IsAdmin);
        return new EmptyResult();
    }

    public string PagePath(bool admin) => $"/servers/{Uri.EscapeDataString(View.Name)}{(admin ? "/admin" : "")}";

    // Why the console can't be used, for its tab. GameModeManager's reasons come in English; the two an owner fixes get the
    // steps in the viewer's language: Panel.Console is off (its default), or RCON isn't set up
    public static HtmlString ConsoleHelp(ConsoleInfo console) =>
        GmmSettings.ConsoleOff(console)
            ? Lang.Code(Lang.T("The console is off. To turn it on, set {0} in the {1} block of {2} and a strong {3}, then restart the server with {4}."), "\"Console\": true", "Panel", "GameModeManager.json", "rcon_password", "-usercon")
        : console.Reason?.Contains("-usercon", StringComparison.Ordinal) == true
            ? Lang.Code(Lang.T("RCON isn't set up. Set a strong {0}, then restart the server with {1}."), "rcon_password", "-usercon")
        : Lang.Code(console.Reason ?? Lang.T("The console isn't available on this server."));
}
