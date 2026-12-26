using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace GmmPanel.Auth;

// A fresh sign-in for what could hurt most (the web console, Site settings, backups), as GitHub's sudo mode: a stolen or
// forgotten session cookie alone can't do them once its Steam sign-in is over an hour old. The time of the sign-in rides in
// the cookie's properties, which keep it as the session slides on; a new Steam sign-in stamps it again.
public static class StepUp
{
    private const string Key = "signedin";
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    public static void Stamp(AuthenticationProperties properties) => Stamp(properties, DateTimeOffset.UtcNow);

    internal static void Stamp(AuthenticationProperties properties, DateTimeOffset at) =>
        properties.Items[Key] = at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    public static async Task<bool> FreshAsync(HttpContext http) => await Proof.OfAsync(http) != null;

    // What CommandService asks for before it sends a console line, so no page can skip the check. Made only here: from the
    // request's own cookie, for whoever signed in through Steam within the hour; or for a scheduled task's run, which nobody
    // signs in for, so CommandService checks instead that its maker is still a panel admin there
    public sealed class Proof
    {
        private Proof(string steamId, bool scheduled)
        {
            SteamId = steamId;
            Scheduled = scheduled;
        }

        public string SteamId { get; }
        public bool Scheduled { get; }

        // Null when the sign-in is over an hour old, or there's none
        public static async Task<Proof?> OfAsync(HttpContext http)
        {
            AuthenticateResult auth = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            bool fresh = auth.Succeeded && auth.Properties?.Items.TryGetValue(Key, out string? value) == true
                && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long at)
                && DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(at) <= Window;
            return fresh && auth.Principal?.FindFirst(PanelUser.SteamIdClaim)?.Value is { } steamId ? new Proof(steamId, scheduled: false) : null;
        }

        public static Proof ForTask(PanelUser maker) => new(maker.SteamId, scheduled: true);
    }
}

// A page that draws a refused form again with what was typed in it (Site settings) does so for a stale sign-in too, and
// says to sign in again in another tab: a trip to Steam and back would lose the text
public interface IRedrawsForm
{
    IActionResult SignInFirst();
}

// On a page: its POSTs need a fresh sign-in; a stale one goes to Steam and back to the page (htmx follows HX-Redirect).
// A GET that hands out what's guarded checks for itself (Site's backup download). Before the first panel admin there's no
// session worth taking and the setup code guards the wizard, so its first steps (the code, Steam) go through
[AttributeUsage(AttributeTargets.Class)]
public sealed class StepUpAttribute : Attribute, IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        HttpContext http = context.HttpContext;
        if (!HttpMethods.IsPost(http.Request.Method) || http.RequestServices.GetService<SetupState>()?.Needed == true || await StepUp.FreshAsync(http))
        {
            await next();
            return;
        }
        string signIn = "/signin?ReturnUrl=" + Uri.EscapeDataString(http.Request.Path.Value ?? "/");
        if (http.Request.Headers.ContainsKey("HX-Request"))
        {
            http.Response.Headers["HX-Redirect"] = signIn;
            context.Result = new NoContentResult();
        }
        else
            context.Result = context.HandlerInstance is IRedrawsForm page ? page.SignInFirst() : new LocalRedirectResult(signIn);
    }
}
