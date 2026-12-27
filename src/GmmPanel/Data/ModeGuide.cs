using System.Text;

namespace GmmPanel.Data;

// What a game mode is and what playing it trains, for the Game modes page. The owner's own words first (Site settings,
// Appearance), a line for each mode with the skills it trains after a second "|":
//   Battle Ball | Get the ball into the other team's goal | Teamwork, Movement | 5 minutes a half | Fall damage off
// (what comes after that are its settings, in place of ModeRules'), else the panel's, for the modes many servers have. Found by name, so "Awp Only" is AWP and "Retakes (Valve)" is Retakes. Null
// for a mode neither knows
// Text: in a few words, for the list of modes. More: the rest of it, for the mode's own page
public sealed record ModeGuide(string Text, List<ModeGuide.Skill> Skills, string More = "", List<string>? Rules = null)
{
    public sealed record Skill(string Name, string Icon);

    // In the reader's language. Only what's true of the mode on any server: no round counts, team sizes that a cfg changes, or commands
    private static (string[] Names, string Text, string More, Skill[] Skills)[] Known()
    {
        var (aim, movement, air, reaction, crosshair, spray, sense, team, grenades, maps) = (Trained[0](), Trained[1](), Trained[2](), Trained[3](), Trained[4](), Trained[5](), Trained[6](), Trained[7](), Trained[8](), Trained[9]());
        return
        [
            (["casual"], Lang.T("The usual rounds at a relaxed pace. Good for learning the maps."), Lang.T("One team plants the bomb, the other stops them, and nobody minds if you're still finding your way. The place to start if you're new."), [maps, sense]),
            (["competitive", "5v5"], Lang.T("The full game. Buy, plan and win rounds as a team."), Lang.T("One side attacks, the other defends, then you swap. What you buy, the grenades you throw and what you tell your team matter as much as your aim."), [sense, team, grenades]),
            (["wingman", "2v2"], Lang.T("Two against two on a single bombsite."), Lang.T("Shorter rounds, smaller maps and just one teammate to count on. Quick to learn and quick to finish."), [team, sense, aim]),
            (["rush"], Lang.T("Small teams and very short rounds."), Lang.T("There's hardly time to wait, so pick a fight and go for it."), [aim, reaction, team]),
            (["deathmatch", "ffa"], Lang.T("Die, respawn and get straight back into the fight."), Lang.T("Take the weapon you want to work on and get as many kills as you can before time runs out. The best warm-up before a match."), [aim, spray, reaction]),
            (["arms race", "gun game", "gungame"], Lang.T("Every kill gets you the next weapon. The first through them all wins."), Lang.T("The guns keep changing, so you have to be good with all of them, down to the knife."), [aim, reaction]),
            (["one in the chamber", "oitc"], Lang.T("One bullet each. A kill earns you another."), Lang.T("Miss, and you're left with your knife until you get a kill or die."), [aim, reaction]),
            (["retakes", "retake"], Lang.T("The bomb is already planted. Take the site back, or hold it."), Lang.T("Every round starts where the hard part of a match begins. The quickest way to practice clutches, trades and defuses."), [team, sense, crosshair]),
            (["executes", "execute"], Lang.T("One team hits a bombsite with a set plan, the other has to stop it."), Lang.T("Smokes, flashes and timing decide the round. Learn the plays here and use them in your own matches."), [grenades, team, crosshair]),
            (["prefire"], Lang.T("Clear the usual angles against bots before they shoot you."), Lang.T("They stand where players usually hide, so you learn which corner comes next. Run a route until it's automatic."), [crosshair, maps, aim]),
            (["practice", "prac"], Lang.T("Try out grenades, spots and routes in your own time."), Lang.T("Nobody is trying to win. Throw a smoke again and again, walk the map and work out your setups before a match."), [grenades, maps]),
            (["1v1", "arena", "arenas"], Lang.T("One against one. Win to move up an arena, lose to move down."), Lang.T("No teammates and no excuses, just a new duel every round against someone close to your level."), [aim, reaction, spray]),
            (["aim"], Lang.T("Small, simple maps where the better shot wins."), Lang.T("No long walks and no waiting, just one duel after another. Good for warming up and for learning how each rifle kicks."), [aim, spray]),
            (["awp"], Lang.T("Snipers only, so every shot counts."), Lang.T("Hold an angle, hit the shot and move before someone answers. Good for flicks and for patience."), [aim, reaction]),
            (["scoutzknivez", "flying scoutsman"], Lang.T("Scouts, knives and low gravity."), Lang.T("You jump high and float for a long time, so most fights happen in the air. Time your shot, or get close enough for the knife."), [aim, air]),
            (["surf"], Lang.T("Slide along the ramps and keep your speed all the way to the end."), Lang.T("Hold the strafe key towards the ramp, leave forward alone and steer with the mouse. Nothing teaches smooth mouse control faster."), [movement, air]),
            (["bhop", "bunnyhop"], Lang.T("Chain your jumps to go faster and reach the end."), Lang.T("Jump the moment you land, and turn with the mouse while you strafe. Keep the rhythm and the speed comes on its own."), [movement, air]),
            (["kreedz", "kz"], Lang.T("Climb to the top of the map with long, exact jumps."), Lang.T("There's no shooting and no rush. It's about long jumps, ladders and ledges, one section at a time."), [movement, air]),
            (["course"], Lang.T("Jump your way through an obstacle course."), Lang.T("Moving platforms, tight jumps and traps stand between you and the finish. Fall, and you try again."), [movement]),
            (["deathrun"], Lang.T("Get past the traps while someone else sets them off."), Lang.T("The runners have to reach the end of the map alive. Watch, wait for the right moment and go."), [movement, reaction]),
            (["hide n seek", "hide and seek", "hns"], Lang.T("One team hides, the other goes looking."), Lang.T("Hiders use high spots and quick jumps to stay out of reach. Seekers have to find them all before time runs out."), [movement, maps]),
            (["capture the flag", "ctf"], Lang.T("Grab the other team's flag and bring it home."), Lang.T("Attack, defend or escort whoever has the flag. The team that brings home the most wins."), [team, movement]),
            (["battle royale"], Lang.T("Find weapons and be the last one standing."), Lang.T("Everyone starts with next to nothing. Look for gear, choose your fights and outlast the rest."), [sense, aim]),
            (["soccer", "football"], Lang.T("Two teams, one ball and two goals."), Lang.T("Pass, shoot and save as on a real pitch. Speed and a good position beat aim here."), [team, movement]),
            (["minigames", "mini games"], Lang.T("Quick games that change all the time."), Lang.T("One round might be a race, the next a fight or a puzzle. Easy to get into and never serious."), [movement, reaction])
        ];
    }

    private static readonly Func<Skill>[] Trained =
    [
        () => new(Lang.T("Aim"), "crosshair"), () => new(Lang.T("Movement"), "fast"), () => new(Lang.T("Air control"), "feather"), () => new(Lang.T("Reaction time"), "timer"),
        () => new(Lang.T("Crosshair placement"), "logo-cross"), () => new(Lang.T("Spray control"), "fire"), () => new(Lang.T("Game sense"), "eye"), () => new(Lang.T("Teamwork"), "teamplayer"),
        () => new(Lang.T("Grenades"), "grenade"), () => new(Lang.T("Map knowledge"), "map")
    ];

    // Which skill of the panel's a word is, in any of its languages (English first): the owner writes in one, their readers have
    // others, and the icon is the same for all of them
    private static readonly Lazy<Dictionary<string, Func<Skill>>> Spoken = new(() =>
    {
        var named = new Dictionary<string, Func<Skill>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, _) in Lang.Languages)
            foreach (var skill in Trained)
                named.TryAdd(Lang.In(code, () => skill().Name), skill);
        return named;
    });

    // The guide for any mode, by its name as players see it. own: the owner's lines
    public static Func<string, ModeGuide?> Reader(string own)
    {
        // One of the panel's skills has its icon, and its name in the reader's language as in the panel's own lines. Any other is
        // the owner's word with the usual icon
        static Skill Named(string name) => Spoken.Value.TryGetValue(name, out var skill) ? skill() : new(name, "star");
        var lines = own.Split('\n').Select(line => line.Split('|', StringSplitOptions.TrimEntries)).Where(parts => parts[0].Length > 0)
            .Select(parts => (Names: List(parts[0]).Select(Key).ToArray(), Guide: new ModeGuide(parts.ElementAtOrDefault(1) ?? "", List(parts.ElementAtOrDefault(2) ?? "").Select(Named).ToList(),
                Rules: parts.Length > 3 ? parts.Skip(3).Where(rule => rule.Length > 0).ToList() : null))).ToArray();
        var known = Known().Select(k => (k.Names, Guide: new ModeGuide(k.Text, k.Skills.ToList(), k.More))).ToArray();
        return mode => Closest(lines, Key(mode)) ?? Closest(known, Key(mode));
    }

    private static string[] List(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    // The longest name that is the mode's, or that it starts with
    private static ModeGuide? Closest((string[] Names, ModeGuide Guide)[] guides, string mode) => guides.SelectMany(g => g.Names.Select(name => (Name: name, g.Guide)))
        .Where(g => g.Name.Length > 0 && (mode == g.Name || mode.StartsWith(g.Name + " ", StringComparison.Ordinal))).OrderByDescending(g => g.Name.Length).FirstOrDefault().Guide;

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
