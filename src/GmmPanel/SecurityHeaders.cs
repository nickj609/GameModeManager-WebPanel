namespace GmmPanel;

// Every response: no inline scripts or styles, no framing, nothing sent to other sites. Pictures only from here and
// Steam's avatar hosts (the signed-in person's Steam picture). form-action allows Steam
// because the sign-in form redirects there.
public static class SecurityHeaders
{
    private const string Policy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: https://avatars.steamstatic.com https://avatars.akamai.steamstatic.com https://avatars.cloudflare.steamstatic.com https://avatars.fastly.steamstatic.com; media-src 'self'; connect-src 'self'; " +
        "font-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'; " +
        "form-action 'self' https://steamcommunity.com";

    // The status widget (/widget/<server>) is made to sit in another site's page: any site may frame it. It has no forms and
    // shows nothing that isn't on the public dashboard.
    private static readonly string WidgetPolicy = Policy.Replace("frame-ancestors 'none'", "frame-ancestors *");

    // A profile (public or their own) and its loadouts show the pictures only, as the Store does its agents'
    private static readonly string ProfilePolicy = Policy.Replace("img-src 'self'", $"img-src 'self' {Agents.Skins.Pictures}");

    // The Skins page shows WeaponPaints' own pictures, and 3D models (skins3d.js), each from its GitHub repository. The models
    // carry their own textures, which three.js reads through blob: addresses
    private static readonly string SkinsPolicy = Policy
        .Replace("img-src 'self'", $"img-src 'self' blob: {Agents.Skins.Pictures} {Data.Skins3d.Repository}")
        .Replace("connect-src 'self'", $"connect-src 'self' blob: {Data.Skins3d.Repository}");

    public static Task Add(HttpContext context, Func<Task> next)
    {
        IHeaderDictionary headers = context.Response.Headers;
        bool widget = context.Request.Path.StartsWithSegments("/widget");
        headers.ContentSecurityPolicy = widget ? WidgetPolicy : context.Request.Path.StartsWithSegments("/skins") ? SkinsPolicy
            : context.Request.Path.StartsWithSegments("/u") || context.Request.Path.StartsWithSegments("/profile") || context.Request.Path.StartsWithSegments("/store") ? ProfilePolicy : Policy;
        headers.XContentTypeOptions = "nosniff";
        if (!widget)
            headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "same-origin";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
        context.Response.OnStarting(() =>
        {
            NoStore(context);
            return Task.CompletedTask;
        });
        return next();
    }

    // A signed-in page carries what that person may see, and an export is a file of records about people: neither is kept
    // by the browser's cache or one on the way (a shared computer, a proxy). Pages and files that say how they're cached
    // (static files, /media, the art) keep it; an export never does
    internal static void NoStore(HttpContext context)
    {
        IHeaderDictionary headers = context.Response.Headers;
        bool export = headers.ContentDisposition.ToString().StartsWith("attachment", StringComparison.OrdinalIgnoreCase);
        if (export || (context.User.Identity?.IsAuthenticated == true && headers.CacheControl.Count == 0))
            headers.CacheControl = "no-store, private";
    }
}
