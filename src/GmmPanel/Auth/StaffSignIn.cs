using GmmPanel.Agents;
using GmmPanel.Data;
using Microsoft.AspNetCore.Authentication;

namespace GmmPanel.Auth;

// The audit log's "sign in" for staff whose rights are a server's admin flags. Program.cs writes a panel admin's at once; who
// else is staff only the servers know, and they're asked by the first page that needs it. So each request looks at what's
// known by its end, and writes the line once for each sign-in (Sessions). A player's sign-in isn't written
public static class StaffSignIn
{
    public static void Note(HttpContext context, PanelStore store)
    {
        if (context.User.Identity?.IsAuthenticated != true || PanelUser.From(context.User, store) is not { Entry: null } user
            || context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties?.Items.TryGetValue(Sessions.Key, out string? id) != true || id == null)
            return;
        Sessions sessions = context.RequestServices.GetRequiredService<Sessions>();
        AccessService rights = context.RequestServices.GetRequiredService<AccessService>();
        if (sessions.Noted(id) || !store.Current.Servers.Any(server => rights.Known(user, server.Name)?.IsStaff == true) || !sessions.Note(id))
            return;
        context.RequestServices.GetRequiredService<AuditLog>()
            .Write(user.Audit, "sign in", null, true, $"staff, from {context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}");
    }
}
