using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GmmPanel.Pages;

// The status codes' page (Program.cs shows it in the refused request's place, for a form as a form). It changes nothing, so it
// asks for no antiforgery token: a form refused for an old one would be refused here too, and the answer be a white page
[IgnoreAntiforgeryToken]
public sealed class ErrorModel : PageModel
{
}
