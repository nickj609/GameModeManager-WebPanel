using System.Text;

namespace GmmPanel.Data;

// What a game mode is and what playing it trains, for the Game modes page. The owner's own words first (Site settings,
// Appearance), a line for each mode with what it helps with after a second "|":
//   Battle Ball | Get the ball into the other team's goal | Teamwork, Movement
// else the panel's, for the modes many servers have. Found by name, so "Awp Only" is AWP and "Retakes (Valve)" is Retakes. Null
// for a mode neither knows
public sealed record ModeGuide(string Text, List<string> Skills)
{
    // In the reader's language. Only what's true of the mode on any server: no round counts, team sizes that a cfg changes, or commands
    private static (string[] Names, string Text, string[] Skills)[] Known()
    {
        string aim = Lang.T("Aim"), movement = Lang.T("Movement"), air = Lang.T("Air control"), reaction = Lang.T("Reaction time"), crosshair = Lang.T("Crosshair placement"),
            spray = Lang.T("Spray control"), sense = Lang.T("Game sense"), team = Lang.T("Teamwork"), grenades = Lang.T("Grenades"), maps = Lang.T("Map knowledge");
        return
        [
            (["casual"], Lang.T("The usual rounds at a relaxed pace. Good for learning the maps."), [maps, sense]),
            (["competitive", "5v5"], Lang.T("The full game. Buy, plan and win rounds as a team."), [sense, team, grenades]),
            (["wingman", "2v2"], Lang.T("Two against two on a single bombsite."), [team, sense, aim]),
            (["rush"], Lang.T("Small teams and very short rounds."), [aim, reaction, team]),
            (["deathmatch", "ffa"], Lang.T("Die, respawn and get straight back into the fight."), [aim, spray, reaction]),
            (["arms race", "gun game", "gungame"], Lang.T("Every kill gets you the next weapon. The first through them all wins."), [aim, reaction]),
            (["one in the chamber", "oitc"], Lang.T("One bullet each. A kill earns you another."), [aim, reaction]),
            (["retakes", "retake"], Lang.T("The bomb is already planted. Take the site back, or hold it."), [team, sense, crosshair]),
            (["executes", "execute"], Lang.T("One team hits a bombsite with a set plan, the other has to stop it."), [grenades, team, crosshair]),
            (["prefire"], Lang.T("Clear the usual angles against bots before they shoot you."), [crosshair, maps, aim]),
            (["practice", "prac"], Lang.T("Try out grenades, spots and routes in your own time."), [grenades, maps]),
            (["1v1", "arena", "arenas"], Lang.T("One against one. Win to move up an arena, lose to move down."), [aim, reaction, spray]),
            (["aim"], Lang.T("Small, simple maps where the better shot wins."), [aim, spray]),
            (["awp"], Lang.T("Snipers only, so every shot counts."), [aim, reaction]),
            (["scoutzknivez", "flying scoutsman"], Lang.T("Scouts, knives and low gravity."), [aim, air]),
            (["surf"], Lang.T("Slide along the ramps and keep your speed all the way to the end."), [movement, air]),
            (["bhop", "bunnyhop"], Lang.T("Chain your jumps to go faster and reach the end."), [movement, air]),
            (["kreedz", "kz"], Lang.T("Climb to the top of the map with long, exact jumps."), [movement, air]),
            (["course"], Lang.T("Jump your way through an obstacle course."), [movement]),
            (["deathrun"], Lang.T("Get past the traps while someone else sets them off."), [movement, reaction]),
            (["hide n seek", "hide and seek", "hns"], Lang.T("One team hides, the other goes looking."), [movement, maps]),
            (["capture the flag", "ctf"], Lang.T("Grab the other team's flag and bring it home."), [team, movement]),
            (["battle royale"], Lang.T("Find weapons and be the last one standing."), [sense, aim]),
            (["soccer", "football"], Lang.T("Two teams, one ball and two goals."), [team, movement]),
            (["minigames", "mini games"], Lang.T("Quick games that change all the time."), [])
        ];
    }

    // The guide for any mode, by its name as players see it. own: the owner's lines
    public static Func<string, ModeGuide?> Reader(string own)
    {
        var lines = own.Split('\n').Select(line => line.Split('|', 3, StringSplitOptions.TrimEntries)).Where(parts => parts[0].Length > 0)
            .Select(parts => (Names: List(parts[0]).Select(Key).ToArray(), Text: parts.ElementAtOrDefault(1) ?? "", Skills: List(parts.ElementAtOrDefault(2) ?? ""))).ToArray();
        var known = Known();
        return mode => Closest(lines, Key(mode)) ?? Closest(known, Key(mode));
    }

    private static string[] List(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    // The longest name that is the mode's, or that it starts with
    private static ModeGuide? Closest((string[] Names, string Text, string[] Skills)[] guides, string mode)
    {
        var found = guides.SelectMany(g => g.Names.Select(name => (Name: name, Guide: g)))
            .Where(g => g.Name.Length > 0 && (mode == g.Name || mode.StartsWith(g.Name + " ", StringComparison.Ordinal))).OrderByDescending(g => g.Name.Length).ToList();
        return found.Count == 0 ? null : new ModeGuide(found[0].Guide.Text, found[0].Guide.Skills.ToList());
    }

    // "Hide 'N' Seek (Valve)" → "hide n seek valve"
    private static string Key(string name)
    {
        var key = new StringBuilder();
        foreach (char c in name.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
                key.Append(c);
            else if (key.Length > 0 && key[^1] != ' ')
                key.Append(' ');
        }
        return key.ToString().TrimEnd();
    }
}
