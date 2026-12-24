using System.Net;

namespace GmmPanel.Auth;

// Development sign-in without Steam: only in Development, only from this machine and addressed to it (a Host of localhost
// or a loopback address, so a site that points its own name at 127.0.0.1 can't use it), and only when the request didn't
// come through Cloudflare. It signs in as Panel:DevSignInAs, or one of the demo accounts FakeAgent knows (to try how a
// player or a server admin sees it), and no other SteamID.
public static class DevSignIn
{
    // tools/demo.sh's people: 76561198000000000 the owner, ...001 a moderator ... ...005 a moderator on Production only
    public static readonly string[] DemoIds = Enumerable.Range(0, 6).Select(n => $"7656119800000000{n}").ToArray();

    // The configured SteamID when the development sign-in may be used here, else null
    public static string? SteamId(HttpContext context)
    {
        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        var environment = context.RequestServices.GetRequiredService<IWebHostEnvironment>();
        string? steamId = configuration["Panel:DevSignInAs"]?.Trim();
        if (!environment.IsDevelopment() || string.IsNullOrWhiteSpace(steamId))
            return null;
        IPAddress? from = context.Connection.RemoteIpAddress;
        bool local = from != null && IPAddress.IsLoopback(from);
        var headers = context.Request.Headers;
        bool viaCloudflare = headers.ContainsKey("CF-Connecting-IP") || headers.ContainsKey("CF-Ray") || headers.ContainsKey("X-Forwarded-For");
        return local && LoopbackHost(context.Request.Host) && !viaCloudflare ? steamId : null;
    }

    // Whom to sign in as: the configured SteamID when none is typed, or a demo account. Null: not here, or another SteamID
    public static string? Pick(HttpContext context, string? typed)
    {
        string? configured = SteamId(context);
        typed = typed?.Trim();
        if (configured == null)
            return null;
        if (string.IsNullOrEmpty(typed) || typed == configured)
            return configured;
        return DemoIds.Contains(typed) ? typed : null;
    }

    // localhost, a 127.x address or [::1], on any port
    internal static bool LoopbackHost(HostString host)
    {
        string name = host.HasValue ? host.Host.Trim('[', ']') : "";
        return name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(name, out IPAddress? address) && IPAddress.IsLoopback(address));
    }
}
