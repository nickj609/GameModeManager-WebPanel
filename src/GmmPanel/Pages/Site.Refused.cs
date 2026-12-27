using System.Text.Json;
using GmmPanel.Auth;
using Microsoft.AspNetCore.Mvc;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// Site settings, a form that's refused: the page is drawn again as it's saved, and the banner that says why carries what was
// typed (Site.cshtml). staff.js puts that back into its form, in its section or pop-up, with the banner beside it. One way for
// every form here, so a new one needs nothing. The files that were picked can't come back: a browser lets no page pick one
public partial class SiteModel : IRedrawsForm
{
    // Form: its handler. Typed: its fields as JSON, each with every value sent. SignIn: refused for an old sign-in
    public sealed record RefusedForm(string Form, string Typed, bool SignIn);
    public RefusedForm? Refused { get; private set; }

    protected override Task<IActionResult?> NotSavedAsync(string problem) => Task.FromResult<IActionResult?>(Fail(problem));

    private IActionResult Fail(string message, bool signIn = false)
    {
        Message = message;
        Failed = true;
        if (Request.HasFormContentType)
        {
            string form = Request.Query["handler"].ToString();
            Refused = new RefusedForm(form, JsonSerializer.Serialize(Request.Form.Where(field => !Secret(form, field.Key, field.Value.ToString()))
                .ToDictionary(field => field.Key, field => field.Value.ToArray())), signIn);
        }
        return Page();
    }

    // Never sent back to the page: the form's token, and a webhook's address, which is as good as a password. Not one typed
    // wrong either, nor one pasted into another form
    private static bool Secret(string form, string field, string value) =>
        field.StartsWith("__", StringComparison.Ordinal) || (field == "url" && form.Equals("Discord", StringComparison.OrdinalIgnoreCase))
        || value.Contains("/api/webhooks/", StringComparison.OrdinalIgnoreCase);

    // The Steam sign-in turned an hour old while they typed (StepUp): signing in again in another tab leaves this one as it is
    public IActionResult SignInFirst() => Fail(T("Your sign-in is over an hour old. Sign in again, then try again here."), signIn: true);
}
