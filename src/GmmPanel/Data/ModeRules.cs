using System.Globalization;

namespace GmmPanel.Data;

// What a mode is set to, in words, as the game lists it while it loads: rounds, friendly fire, respawns, weapons ... From the
// ConVars GameModeManager finds in the mode's cfgs (ModeInfo.Rules, only the names used here), so a line is there only when
// they say so. The owner's own lines (ModeGuide) take their place
public static class ModeRules
{
    public sealed record Rule(string Icon, string Text);

    // map: the mode's first one; its kind says which of the game's round times counts
    public static List<Rule> Of(Dictionary<string, string>? convars, string map)
    {
        var rules = new List<Rule>();
        if (convars == null)
            return rules;
        double? Number(string name) => double.TryParse(convars.GetValueOrDefault(name) switch { "true" => "1", "false" => "0", var value => value }, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : null;
        bool Is(string name, double value) => Number(name) == value;
        void Add(string icon, string text) => rules.Add(new(icon, text));

        // A cfg says "none" with rounds that never end (mp_ignore_round_win_conditions), or with a number nobody plays to
        bool endless = Is("mp_ignore_round_win_conditions", 1);
        int rounds = endless || Number("mp_maxrounds") is not (> 0 and <= 60 and var most) ? 0 : (int)most;
        double minutes = Number(map.StartsWith("de_", StringComparison.OrdinalIgnoreCase) ? "mp_roundtime_defuse" : map.StartsWith("cs_", StringComparison.OrdinalIgnoreCase) ? "mp_roundtime_hostage" : "mp_roundtime") is > 0 and var set
            ? set : Number("mp_roundtime") ?? 0;
        double limit = Number("mp_timelimit") ?? 0;
        if (rounds > 0)
            Add("replay", Is("mp_match_can_clinch", 0) ? Lang.N(rounds, "{0} round", "{0} rounds") : Lang.N(rounds, "{0} round, first to {1}", "{0} rounds, first to {1}", rounds / 2 + 1));
        if (rounds == 0 && limit is > 0 and <= 120)
            Add("clock", Lang.N((int)limit, "{0} minute a map", "{0} minutes a map"));
        else if (!endless && minutes is >= 0.5 and <= 30)   // Less is only the time before the bomb is planted (Retakes)
            Add("clock", Lang.F("{0} a round", TimeSpan.FromMinutes(minutes).ToString(@"m\:ss", CultureInfo.InvariantCulture)));
        else if (!endless && minutes > 120)
            Add("clock", Lang.T("No time limit"));
        if (rounds > 0 && Is("mp_overtime_enable", 1))
            Add("timer", Lang.T("Overtime on a draw"));

        // Friendly fire can be on and do nothing: Valve's Casual takes all of its damage away
        if (Is("mp_teammates_are_enemies", 1))
            Add("crosshair", Lang.T("Everyone for themselves"));
        else if (Is("mp_friendlyfire", 0) || (Is("mp_friendlyfire", 1) && Is("ff_damage_reduction_bullets", 0)))
            Add("teamplayer", Lang.T("Friendly fire off"));
        else if (Is("mp_friendlyfire", 1))
            Add("teamplayer", Lang.T("Friendly fire on"));
        // 0: through each other, 1: solid, 2: only on top of each other
        if (Number("mp_solid_teammates") is { } solid)
            Add("players", Lang.T(solid == 1 ? "Team collision on" : "Team collision off"));
        // With rounds to win, a plugin has a say in it (1v1 arenas: not before the next duel)
        if (rounds == 0 && Is("mp_respawn_on_death_ct", 1) && Is("mp_respawn_on_death_t", 1))
            Add("refresh", Lang.T("Respawn when you die"));
        if (Is("mp_randomspawn", 1))
            Add("random", Lang.T("Random spawns"));

        // Without money nothing is bought, except in deathmatch, where it's free
        bool broke = Is("mp_startmoney", 0);
        if (Is("mp_buy_anywhere", 1) && (!broke || Is("mp_respawn_on_death_ct", 1)))
            Add("store", Lang.T("Buy anywhere"));
        else if (broke || Is("mp_buytime", 0))
        {
            string guns = Only(convars);
            Add(guns.Length > 0 ? "crosshair" : "coin", guns.Length > 0 ? guns : Lang.T("No buying"));
        }
        if (Is("mp_damage_headshot_only", 1))
            Add("crosshair", Lang.T("Headshots only"));
        if (Number("sv_infinite_ammo") > 0)
            Add("fire", Lang.T("Unlimited ammo"));
        if (Number("mp_free_armor") > 0)
            Add("shield", Lang.T("Free armor"));

        if (Number("sv_gravity") is { } gravity && gravity != 800)
            Add("feather", Lang.T(gravity < 800 ? "Low gravity" : "High gravity"));
        if (Is("sv_autobunnyhopping", 1))
            Add("fast", Lang.T("Hold jump to bunny hop"));
        if (Number("sv_airaccelerate") >= 100)
            Add("feather", Lang.T("Faster air strafing"));
        if (Is("sv_falldamage_scale", 0))
            Add("heart", Lang.T("Fall damage off"));
        if (Is("sv_full_alltalk", 1))
            Add("chat", Lang.T("Both teams hear each other"));
        return rules;
    }

    // "AWP only", when nothing can be bought or found and both teams get the same guns
    private static string Only(Dictionary<string, string> convars)
    {
        string? Gun(string slot) => convars.GetValueOrDefault("mp_ct_default_" + slot) is { } ct && ct == convars.GetValueOrDefault("mp_t_default_" + slot) ? ct : null;
        if (Gun("primary") is not { } primary || Gun("secondary") is not { } secondary || convars.GetValueOrDefault("mp_weapons_allow_map_placed") != "0")
            return "";
        var names = new[] { primary, secondary }.Where(gun => gun.Length > 0).Select(gun => Guns.GetValueOrDefault(gun.Replace("weapon_", ""), "")).ToList();
        return names.Count == 0 || names.Contains("") ? "" : names.Count == 1 ? Lang.F("{0} only", names[0]) : Lang.F("{0} and {1} only", names[0], names[1]);
    }

    private static readonly Dictionary<string, string> Guns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ssg08"] = "SSG 08", ["awp"] = "AWP", ["scar20"] = "SCAR-20", ["g3sg1"] = "G3SG1", ["ak47"] = "AK-47", ["m4a1"] = "M4A4", ["m4a1_silencer"] = "M4A1-S", ["aug"] = "AUG", ["sg556"] = "SG 553",
        ["famas"] = "FAMAS", ["galilar"] = "Galil AR", ["mp9"] = "MP9", ["mac10"] = "MAC-10", ["mp7"] = "MP7", ["mp5sd"] = "MP5-SD", ["ump45"] = "UMP-45", ["p90"] = "P90", ["bizon"] = "PP-Bizon",
        ["nova"] = "Nova", ["xm1014"] = "XM1014", ["mag7"] = "MAG-7", ["sawedoff"] = "Sawed-Off", ["m249"] = "M249", ["negev"] = "Negev", ["deagle"] = "Desert Eagle", ["revolver"] = "R8 Revolver",
        ["usp_silencer"] = "USP-S", ["hkp2000"] = "P2000", ["glock"] = "Glock-18", ["p250"] = "P250", ["fiveseven"] = "Five-SeveN", ["tec9"] = "Tec-9", ["cz75a"] = "CZ75-Auto", ["elite"] = "Dual Berettas"
    };
}
