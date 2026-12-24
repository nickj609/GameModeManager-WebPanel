namespace GmmPanel.Agents;

// Which GameModeManager the panel is built for. A server running an older one still connects, but the panel's newer pages
// (Who's on, plugin data, rotation saving ...) don't work there: the Panel page says so, with what to update.
public static class AgentVersion
{
    public static readonly Version Expected = new(2, 4, 0);

    // "2.4.0-test.7b7a6a3" -> 2.4.0; null when it can't be read
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        string core = text.Split('-', '+')[0].Trim();
        return Version.TryParse(core, out Version? v) ? v : null;
    }

    // Null when it's fine; else what's wrong, for the Panel page, in the request's language
    public static string? Problem(ServerView? view)
    {
        if (view?.Connection?.Hello is not { } hello)
            return null;
        Version? have = Parse(hello.GmmVersion);
        if (have == null)
            return Data.Lang.F("Its GameModeManager version ({0}) can't be read.", hello.GmmVersion);
        if (have < Expected)
            return Data.Lang.F("GameModeManager {0} is older than the panel expects ({1}). Some pages won't work there. Update it on that server.", have, Expected);
        if (view.Status is { } s && (s.Roster == null || s.Data == null || s.Server == null))
            return Data.Lang.T("Its GameModeManager doesn't send everything the panel shows (who's on, plugin data). Update it on that server.");
        return null;
    }
}
