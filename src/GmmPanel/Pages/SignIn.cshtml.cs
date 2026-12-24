using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

[EnableRateLimiting("signin")]
public class SignInModel : PageModel
{
    private readonly PanelStore _store;
    private readonly AuditLog _audit;
    private readonly SetupState _setup;

    public SignInModel(PanelStore store, AuditLog audit, SetupState setup)
    {
        _store = store;
        _audit = audit;
        _setup = setup;
    }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool Failed { get; set; }

    public string? DevSignIn { get; private set; }

    // Straight on to Steam, as most Steam sites do: this page only shows after a sign-in Steam didn't finish, or with the
    // development sign-in. Starting it from a link is safe: Steam asks the person themselves, so nobody can be signed in as someone else.
    public IActionResult OnGet()
    {
        DevSignIn = Auth.DevSignIn.SteamId(HttpContext);
        ReturnUrl = SafeReturn();   // Only a page of this panel goes into the form; anything else (another site, javascript:) becomes /
        Failed |= Request.Query["failed"] == "1";   // Steam's failures come back as failed=1, which a bool doesn't bind
        if (!Failed && DevSignIn == null)
            return Challenge(new AuthenticationProperties { RedirectUri = ReturnUrl }, "Steam");
        return Page();
    }

    // Steam's OpenID sign-in. The return address is this panel's own; the Steam handler checks what Steam signed.
    public IActionResult OnPost()
    {
        return Challenge(new AuthenticationProperties { RedirectUri = SafeReturn() }, "Steam");
    }

    // Development: as the configured SteamID, or a demo account typed in (to see the panel as a player or a server's admin)
    public async Task<IActionResult> OnPostDevAsync(string? steamId)
    {
        if (Auth.DevSignIn.SteamId(HttpContext) == null)
            return NotFound();
        if (Auth.DevSignIn.Pick(HttpContext, steamId) is not string id)
            return new ContentResult { StatusCode = StatusCodes.Status400BadRequest, ContentType = "text/plain; charset=utf-8",
                Content = $"Development sign-in takes Panel:DevSignInAs or a demo account ({Auth.DevSignIn.DemoIds[0]} to {Auth.DevSignIn.DemoIds[^1]})." };
        AdminEntry? entry = _store.FindAdmin(id) ?? _setup.Claim(HttpContext, id);
        if (entry == null && _setup.Needed)
            return LocalRedirect("/setup");
        string name = entry?.Name is { Length: > 0 } known ? known : $"Dev player {id[^4..]}";
        _audit.Write($"{name} ({id})", "sign in", null, true, entry != null ? "development sign-in, panel admin" : "development sign-in, player");
        var properties = new AuthenticationProperties();
        StepUp.Stamp(properties);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            PanelUser.Principal(id, name, entry != null ? Roles.Admin : Roles.Player, CookieAuthenticationDefaults.AuthenticationScheme), properties);
        return LocalRedirect(SafeReturn());
    }

    public async Task<IActionResult> OnPostSignOutAsync()
    {
        // Off the list of sign-ins too, so the cookie can't come back
        AuthenticateResult auth = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (auth.Succeeded && PanelUser.From(auth.Principal, _store) is { } me && auth.Properties.Items.TryGetValue(Sessions.Key, out string? sid) && sid != null)
            HttpContext.RequestServices.GetRequiredService<Sessions>().End(me.SteamId, only: sid);
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return LocalRedirect("/");
    }

    private string SafeReturn() => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/";
}
