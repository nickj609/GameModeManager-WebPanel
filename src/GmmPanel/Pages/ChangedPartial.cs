using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// A part of a page that every open tab asks for again and again: sent only when it isn't what the tab already shows, else
// 204 (htmx keeps it as it is). What's compared is the part as it would be sent, so nothing it says can go stale: "3 minutes
// ago" is another text a minute later. Its revision comes along as a hidden field, and the element that asks sends it back
// (hx-include="find [name=rev]", with an empty one in the page to start with)
public sealed class ChangedPartial(PartialViewResult part) : IActionResult
{
    public async Task ExecuteResultAsync(ActionContext context)
    {
        HttpResponse response = context.HttpContext.Response;
        Stream body = response.Body;
        using var made = new MemoryStream();
        response.Body = made;
        try
        {
            await part.ExecuteResultAsync(context);
        }
        finally
        {
            response.Body = body;
        }
        string revision = Convert.ToHexStringLower(SHA256.HashData(made.GetBuffer().AsSpan(0, (int)made.Length)).AsSpan(0, 8));
        if (context.HttpContext.Request.Query["rev"] == revision)
        {
            response.ContentType = null;
            response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }
        made.Position = 0;
        await made.CopyToAsync(body, context.HttpContext.RequestAborted);
        await response.WriteAsync($"<input type=\"hidden\" name=\"rev\" value=\"{revision}\">", context.HttpContext.RequestAborted);
    }
}
