namespace GmmPanel.Agents;

// Which GameModeManager the panel is built for. A server running an older one still connects, but the panel's newer pages
// (Who's on, plugin data, rotation saving ...) don't work there: the Panel page says so, with what to update.
public static class AgentVersion
{
    // What each part of the panel needs from GameModeManager, oldest first: the one list that Expected (the Servers banner)
    // and the Features list (Site settings) read. Feature is its switch in Features, or null for what every panel uses. Add
    // a row when the panel starts using something new an agent sends, and leave it out of older agents in FakeAgent
    // (tools/FakeAgent/OlderAgent.cs, --gmm). The release notes' "Works with" reads these rows
    // (.github/scripts/release-notes.ps1): one row a line.
    public static readonly (string? Feature, Version Needs, string What)[] Table =
    {
        (null, new(2, 4, 0), "Who's on, plugin data and rotation saving"),
        (null, new(2, 4, 1), "Mode changes with their map's picture on Discord, and assists"),
        ("skins", new(2, 5, 0), "Skins"),
        ("store", new(2, 5, 0), "Store"),
        ("vip", new(2, 5, 0), "VIP"),
        ("ranks", new(2, 5, 0), "Ranks and missions"),
        ("ranks", new(2, 6, 0), "The Kills board, stats and achievements"),
        ("alts", new(2, 6, 0), "Linked accounts and shared IPs"),
        ("appeals", new(2, 7, 0), "Appeals sent to the staff of the server that banned"),
        ("store", new(2, 7, 0), "Agents' pictures in the store"),
        (null, new(2, 7, 0), "What Panel.Allow leaves out, turned off on the pages"),
        (null, new(2, 7, 0), "Each mode's settings on Game modes"),
        (null, new(2, 7, 0), "Random vote while player votes are off"),
        (null, new(2, 7, 0), "Commands and a live status while an empty server sleeps"),
        ("ranks", new(2, 7, 0), "The K/D and HS% boards")
    };

    // The version with everything the panel uses
    public static readonly Version Expected = Table.Max(row => row.Needs)!;

    // The oldest it connects to: older ones have no agent
    public static readonly Version Oldest = Table.Min(row => row.Needs)!;

    // The version with all of a feature (its newest row); null when the feature needs nothing newer than Oldest
    public static Version? For(string feature) =>
        Table.Where(row => row.Feature == feature).Select(row => row.Needs).DefaultIfEmpty().Max();

    // The connected servers too old for all of a feature, for its line under Features
    public static List<string> TooOld(IEnumerable<ServerView?> views, string feature) =>
        For(feature) is { } needs
            ? views.Where(view => Parse(view?.Connection?.Hello.GmmVersion) is { } have && have < needs).Select(view => view!.Name).ToList()
            : new();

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
