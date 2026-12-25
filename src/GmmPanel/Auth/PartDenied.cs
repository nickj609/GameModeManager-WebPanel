namespace GmmPanel.Auth;

// A part of a page (an htmx request) that's refused answers 403, which panel.js says in a toast. The redirect to the
// "Access denied" page is for whole pages: htmx would follow it and put that page inside a card or a list
public static class PartDenied
{
    public static Task Answer(HttpContext context, Func<Task> next)
    {
        if (context.Request.Headers.ContainsKey("HX-Request"))
            context.Response.OnStarting(() =>
            {
                HttpResponse response = context.Response;
                if (response.StatusCode == StatusCodes.Status302Found && Path(response.Headers.Location.ToString()) == "/denied")
                {
                    response.StatusCode = StatusCodes.Status403Forbidden;
                    response.Headers.Remove("Location");
                }
                return Task.CompletedTask;
            });
        return next();
    }

    // The cookie sign-in's redirect is a whole address with ?ReturnUrl=, the pages' own only the path
    private static string Path(string location) => (Uri.TryCreate(location, UriKind.Absolute, out Uri? whole) ? whole.AbsolutePath : location.Split('?')[0]).ToLowerInvariant();
}
