using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace GmmPanel.Pages;

// A form bigger than its page takes, refused by the size it says it has: 413, which the error page explains. RequestSizeLimit
// alone fails it while the antiforgery check looks for the token in it, so it's refused as a page that was open too long.
// It's read to its end first and thrown away as it comes: a browser that's still sending when it's answered shows its own
// error instead of the page. Only for a page that asks who's there before its filters run (Site settings: panel admins)
[AttributeUsage(AttributeTargets.Class)]
public sealed class UploadLimitAttribute(long bytes) : Attribute, IAsyncAuthorizationFilter, IOrderedFilter
{
    public int Order => 800;   // RequestSizeLimit's is 900, the antiforgery check's 1000

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        HttpContext http = context.HttpContext;
        if (http.Request.ContentLength is not { } size || size <= bytes)
            return;
        context.Result = new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = null;
        try
        {
            await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            // They stopped sending: nobody waits for the answer
        }
    }
}
