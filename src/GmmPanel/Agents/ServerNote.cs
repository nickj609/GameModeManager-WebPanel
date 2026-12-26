using GmmPanel.Data;
using GmmPanel.Pages;
using GmmPanel.Protocol;

namespace GmmPanel.Agents;

// What's odd about a server's link, for its line in Site settings, in the request's language: a link can be up while nothing
// comes over it, or be another server's. Null when all is well (AgentVersion.Problem says what an older GameModeManager lacks)
public static class ServerNote
{
    // A status comes every 30 seconds. Loading a map holds it back for a while, but not this long
    internal static readonly TimeSpan Silent = TimeSpan.FromMinutes(3);

    // From this version on, GameModeManager's agent works on an empty server too. Before it, the game puts an empty server to
    // sleep and the agent with it (sv_hibernate_when_empty): the link stays up, but nothing comes and no command runs
    private static readonly Version Awake = new(2, 7, 0);

    public static string? Of(ServerView? view, IEnumerable<ServerEntry> servers) => Of(view, servers, DateTimeOffset.UtcNow);

    internal static string? Of(ServerView? view, IEnumerable<ServerEntry> servers, DateTimeOffset now)
    {
        if (view?.Connection is not { } connection)
            return null;
        if (Another(view.Name, connection.Hello, servers) is { } other)
            return Lang.F("Its ServerName is {0}. Check that it has its own token.", other);
        if (view.KeepsChangingAt(now))
            return Lang.T("It keeps reconnecting. Check that no other server uses its token.");
        DateTimeOffset heard = Heard(view, connection);
        if (now - heard < Silent)
            return null;
        return AgentVersion.Parse(connection.Hello.GmmVersion) < Awake
            ? Lang.F("Last heard from {0}. An empty server may be asleep.", Format.Ago(heard))
            : Lang.F("Last heard from {0}. The server may be frozen. Check its log.", Format.Ago(heard));
    }

    // Whether a question to this server may well go unanswered: nothing has come from it for as long as that, or it's an older
    // GameModeManager with nobody on. Another server is asked before it (PublicData, Ranks)
    public static bool MayNotAnswer(ServerView view) => MayNotAnswer(view, DateTimeOffset.UtcNow);

    internal static bool MayNotAnswer(ServerView view, DateTimeOffset now) => view.Connection is not { } connection
        || now - Heard(view, connection) >= Silent || AgentVersion.Parse(connection.Hello.GmmVersion) < Awake && view.Status is not { Players: > 0 };

    private static DateTimeOffset Heard(ServerView view, AgentConnection connection) =>
        view.StatusAt is { } at && at > connection.Since ? at : connection.Since;

    // The other server on the panel that this one's Panel.ServerName names, or null. Its token may be that one's too, and then
    // each shows as the other. Any other name says nothing: the token decides which server it is
    internal static string? Another(string name, HelloMessage hello, IEnumerable<ServerEntry> servers) =>
        hello.Server.Equals(name, StringComparison.OrdinalIgnoreCase) ? null : servers.FirstOrDefault(s => s.Name.Equals(hello.Server, StringComparison.OrdinalIgnoreCase))?.Name;
}
