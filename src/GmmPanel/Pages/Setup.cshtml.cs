using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// The setup wizard. 1: the code from the panel's log and your name. 2: Steam sign-in, which makes you the first panel admin.
// 3: your first game server: its token and the settings to paste into GameModeManager. 4: wait until it connects.
// After the first admin exists, steps 3 and 4 stay here for panel admins, to add more servers: a new server's token, and
// the agent address every later snippet carries, need a Steam sign-in from the last hour (StepUp), as Site settings do.
[StepUp]
public class SetupModel : PanelPage
{
    private readonly SetupState _setup;
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly AuditLog _audit;

    public SetupModel(SetupState setup, PanelStore store, AgentRegistry registry, AuditLog audit)
    {
        _setup = setup;
        _store = store;
        _registry = registry;
        _audit = audit;
    }

    public string Step { get; private set; } = "code";   // code, signin, server, token, wait
    public string? Problem { get; private set; }
    public string? DevSteamId { get; private set; }
    public SiteLook Look => _store.Current.Site;

    // What was typed as "Your name", back in the form when the code is refused
    public string? AdminName { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? Server { get; set; }

    // Filled after a token is made: shown once, never stored
    public string? Token { get; private set; }
    public string AgentUrl { get; private set; } = "";

    public IActionResult OnGet()
    {
        if (_setup.Needed)
        {
            Step = _setup.ProvenName(HttpContext) != null ? "signin" : "code";
            DevSteamId = DevSignIn.SteamId(HttpContext);
            return Page();
        }
        if (Viewer?.IsPanelAdmin != true)
            return Viewer == null ? LocalRedirect("/signin?returnUrl=%2Fsetup") : LocalRedirect("/denied");
        if (Request.Query["step"] == "look")
        {
            Step = "look";
            return Page();
        }
        Step = Server != null && _store.Current.Servers.Any(s => s.Name.Equals(Server, StringComparison.OrdinalIgnoreCase)) ? "wait" : "server";
        AgentUrl = GmmSettings.AgentUrl(_store.Current, Request);
        return Page();
    }

    // Step 1: the code and a name. A wrong code says so; the limiter allows 10 tries a minute from one address.
    public IActionResult OnPostCode(string? code, string? name)
    {
        if (!_setup.Needed)
            return LocalRedirect("/setup");
        Step = "code";
        AdminName = name = (name ?? "").Trim();
        if (!_setup.MayTry(HttpContext))
        {
            Problem = Lang.T("Too many requests. Wait a minute and try again.");
            return Page();
        }
        if (CommandCatalog.TextProblem(name, 40, "Your name", allowEmpty: false) is string bad)
            Problem = bad;
        else if (!_setup.CheckCode(code))
            Problem = Lang.T("That isn't the setup code. It changes each time the panel starts, so use the last one in the log.");
        if (Problem != null)
            return Page();
        _setup.Prove(HttpContext, name);
        return LocalRedirect("/setup");
    }

    // Step 2: Steam. Program.cs's sign-in sees the setup cookie and makes this account the first panel admin.
    public IActionResult OnPostSteam()
    {
        return Challenge(new AuthenticationProperties { RedirectUri = "/setup" }, "Steam");
    }

    // Step 3: a server and its token
    public IActionResult OnPostServer(string? name, string? agentUrl)
    {
        if (Viewer?.IsPanelAdmin != true)
            return LocalRedirect("/denied");
        // The name people see; the server's ID (token, history, links) is made from it
        string label = (name ?? "").Trim();
        name = GmmPanel.Data.ServerNames.NewId(label, _store.Current.Servers.Select(s => s.Name));
        AgentUrl = string.IsNullOrWhiteSpace(agentUrl) ? GmmSettings.AgentUrl(_store.Current, Request) : agentUrl.Trim();
        Step = "server";
        Server = label;   // Back in the form when something is refused
        // Empty: what to type; too long or with quotes: TextProblem says which (in the visitor's language, as the rest)
        if (label.Length == 0)
            Problem = Lang.T("Give the server a name, like Production or Deathmatch #2.");
        else if (CommandCatalog.TextProblem(label, GmmPanel.Data.ServerNames.MaxLabel, "The server name", allowEmpty: false) is string badName)
            Problem = badName;
        else if (GmmSettings.AgentUrlProblem(AgentUrl) is string bad)
            Problem = Lang.T(bad);
        else if (_store.Current.Servers.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            Problem = Taken(name);
        if (Problem != null)
            return Page();
        // The server with its display name, and a new agent address (remembered, so Site settings, Servers shows every
        // server's settings with the same one), as one change; refused if another admin added that ID meanwhile, as a new
        // token for it would cut that server off
        string address = AgentUrl;
        bool remember = address != GmmSettings.AgentUrl(_store.Current, Request);
        if (_store.AddServer(name, label, remember ? data => data.AgentUrl = address : null) is not { } token)
        {
            Problem = Taken(name);
            return Page();
        }
        Token = token;
        Server = name;
        Step = "token";
        _audit.Write(Admin.Audit, $"add server {name}", name, true, "from the setup page");
        return Page();
    }

    private static string Taken(string name) =>
        Lang.F("There's already a server called {0}. Give this one its own name, like {0}-2, or make a new token for it in Site settings, Servers.", name);

    // Step 4, polled: has the server connected yet? Its words in the visitor's language, encoded as the page would
    public IActionResult OnGetWait()
    {
        if (Viewer?.IsPanelAdmin != true || Server == null)
            return StatusCode(StatusCodes.Status403Forbidden);
        ServerView? view = _registry.Find(Server);
        static string Html(string text) => System.Net.WebUtility.HtmlEncode(text);
        return Content(view?.Online == true
            ? $"<span class=\"ind ok\">{Html(Lang.F("{0} is connected", GmmPanel.Data.ServerNames.Label(Server)))}</span> <a class=\"button primary\" href=\"/setup?step=look\">{Html(Lang.T("Make it yours"))}</a> <a class=\"button\" href=\"/overview\">{Html(Lang.T("Go to the dashboard"))}</a>"
            : $"<span class=\"ind caution\">{Html(Lang.T("Waiting for the server to connect"))}</span>", "text/html");
    }

}
