using GmmPanel.Protocol;

namespace GmmPanel.Data;

// What goes in a game server's GameModeManager.json for the panel: the setup page and Site settings, Servers show it. The
// token isn't part of it (it's in panel-secrets.json and doesn't depend on the address), so a changed address only means
// changing Url there: the whole block again would put back what the owner set in it.
public static class GmmSettings
{
    // The address game servers connect to: the one saved in Site settings, else this panel's own address
    public static string AgentUrl(PanelData data, HttpRequest request)
    {
        if (data.AgentUrl.Length > 0)
            return data.AgentUrl;
        string host = request.Host.Host;
        return host is "localhost" or "127.0.0.1" ? $"ws://127.0.0.1:{request.Host.Port ?? 5080}/agent" : $"wss://{host}/agent";
    }

    public static string? AgentUrlProblem(string url) =>
        !Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) || parsed.Scheme is not ("wss" or "ws") || url.Contains('"') || url.Contains('\\')
            ? "The agent address starts with wss:// and ends with /agent, like wss://panel.example.com/agent."
            : !parsed.AbsolutePath.TrimEnd('/').EndsWith("/agent", StringComparison.OrdinalIgnoreCase)
                ? "The agent address ends with /agent, like wss://panel.example.com/agent."
                : null;

    // The agent address's host name when AllowedHosts leaves it out: the panel answers "400" there, to GameModeManager too.
    // Null when it's in it, or when any name is let in
    public static string? RefusedHost(string agentUrl, string? allowedHosts)
    {
        string[] allowed = (allowedHosts ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (allowed.Length == 0 || !Uri.TryCreate(agentUrl, UriKind.Absolute, out Uri? url))
            return null;
        return allowed.Any(name => name is "*" or "[::]" or "0.0.0.0" || name.Equals(url.Host, StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith("*.", StringComparison.Ordinal) && url.Host.EndsWith(name[1..], StringComparison.OrdinalIgnoreCase))) ? null : url.Host;
    }

    // GameModeManager.json's Panel block for one server. The web console is off, as in GameModeManager, unless the server has
    // it on now: pasting the block again (a new address or token) keeps what it had. So does a Panel.Allow that leaves
    // something out (its hello's groups), which would otherwise go back to all
    public static string PanelBlock(string url, string server, bool console = false, IReadOnlyList<string>? allow = null) =>
        "\"Panel\": {\n  \"Enabled\": true,\n  \"Url\": \"" + url + "\",\n  \"ServerName\": \"" + server + "\",\n  \"SecretsFile\": \"panel-secrets.json\",\n"
        + "  \"Console\": " + (console ? "true" : "false") + ",\n  \"PublicAddress\": \"\",\n  \"PluginData\": true,\n  \"Countries\": true"
        + (allow == null ? "" : ",\n  \"Allow\": " + System.Text.Json.JsonSerializer.Serialize(allow)) + "\n}";

    // Whether a server's last status has Panel.Console on (RCON may still need setting up); false when it hasn't reported
    public static bool ConsoleOn(StatusSnapshot? status) => status?.Console is { } console && !ConsoleOff(console);

    // Panel.Console is off: GameModeManager's reason, in English, names the setting
    public static bool ConsoleOff(ConsoleInfo console) =>
        !console.Available && console.Reason?.Contains("Panel.Console", StringComparison.Ordinal) == true;
}
