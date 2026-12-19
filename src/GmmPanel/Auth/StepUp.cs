using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace GmmPanel.Auth;

// A fresh sign-in for what could hurt most (the web console, Site settings), as GitHub's sudo mode: a stolen or forgotten
// session cookie alone can't do them once its Steam sign-in is over an hour old. The time of the sign-in rides in the
// cookie's properties, which keep it as the session slides on; a new Steam sign-in stamps it again.
public static class StepUp
{
    private const string Key = "signedin";
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    public static void Stamp(AuthenticationProperties properties) =>
        properties.Items[Key] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    public static async Task<bool> FreshAsync(HttpContext http)
    {
        AuthenticateResult auth = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return auth.Succeeded && auth.Properties?.Items.TryGetValue(Key, out string? value) == true
            && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long at)
            && DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(at) <= Window;
    }
}

// On a page: its POSTs need a fresh sign-in; a stale one goes to Steam and back to the page (htmx follows HX-Redirect)
[AttributeUsage(AttributeTargets.Class)]
public sealed class StepUpAttribute : Attribute, IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        HttpContext http = context.HttpContext;
        if (!HttpMethods.IsPost(http.Request.Method) || await StepUp.FreshAsync(http))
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
            context.Result = new LocalRedirectResult(signIn);
    }
}
