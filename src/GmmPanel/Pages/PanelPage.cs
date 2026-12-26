using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Pages;

// Pages that know who's looking. Admin is for pages that need someone signed in (the fallback policy already sent everyone
// else to sign in); Viewer is null for a visitor on a public page.
public abstract class PanelPage : PageModel
{
    private PanelUser? _viewer;
    private bool _read;

    public PanelUser? Viewer
    {
        get
        {
            if (!_read)
            {
                _read = true;
                _viewer = User.Identity?.IsAuthenticated == true ? PanelUser.From(User, HttpContext.RequestServices.GetRequiredService<PanelStore>()) : null;
            }
            return _viewer;
        }
    }

    public PanelUser Admin => Viewer ?? throw new InvalidOperationException("Not signed in.");

    // Whether one of the panel's own features is on (Site settings, Features)
    public bool FeatureOn(string id) => Features.On(HttpContext.RequestServices.GetRequiredService<PanelStore>().Current, id);

    // What the viewer may do on a server: their admin flags there (asked once every 2 minutes, then cached). Showing a page
    // (GET) waits at most 2 s for a server that's slow to answer, with the last answer meanwhile; an action waits for it
    public Task<Access> AccessFor(string? server) => AccessAsync(server);

    protected Task<Access> AccessAsync(string? server) => Rights.ForAsync(Viewer, server, Shows);

    // The same on several servers, asked at once: one slow server holds up none of the others
    public Task<Dictionary<string, Access>> AccessForAll(IEnumerable<string> servers) => Rights.ForAllAsync(Viewer, servers, Shows);

    // A punishment the server carried out, when what the panel keeps of it couldn't be saved. Said as done, so nobody sends it again
    protected static GmmPanel.Agents.CommandResult DoneNotSaved => new(true, GmmPanel.Data.Lang.T("Done, but it couldn't be saved here. Check the disk."));

    private AccessService Rights => HttpContext.RequestServices.GetRequiredService<AccessService>();
    private bool Shows => HttpMethods.IsGet(Request.Method) || HttpMethods.IsHead(Request.Method);

    // The servers whose records (reports, chat, who's on, player history) the viewer may read: those where they have the
    // flag. Null means every server (panel admins). Someone who is staff on one server doesn't read another's.
    protected async Task<Func<string, bool>?> ServersWithAsync(string flag)
    {
        if (Viewer?.IsPanelAdmin == true)
            return null;
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Viewer != null)
        {
            var rights = await AccessForAll(HttpContext.RequestServices.GetRequiredService<PanelStore>().Current.Servers.Select(server => server.Name).Where(Viewer.CanUse));
            allowed.UnionWith(rights.Where(right => right.Value.Has(flag)).Select(right => right.Key));
        }
        return allowed.Contains;
    }

    // A form that couldn't be saved (a full disk, a locked file) comes back as the page with what was typed, not as the error
    // page, which loses it. A page whose forms take text says how; null: the error page
    protected virtual Task<IActionResult?> NotSavedAsync(string problem) => Task.FromResult<IActionResult?>(null);

    [NonHandler]   // By its name an override would be a handler of its own, open to whoever asks for it
    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        PageHandlerExecutedContext done = await next();
        if (done.ExceptionHandled || done.Exception is not (SqliteException or IOException or UnauthorizedAccessException) || done.Exception is BadHttpRequestException || !HttpMethods.IsPost(Request.Method))
            return;
        if (await NotSavedAsync(Lang.T("Couldn't be saved. Try again in a minute.")) is not { } page)
            return;
        HttpContext.RequestServices.GetRequiredService<ILogger<PanelPage>>().LogError(done.Exception, "A form on {Page} couldn't be saved", Request.Path);
        done.ExceptionHandled = true;
        done.Result = page;
    }
}
