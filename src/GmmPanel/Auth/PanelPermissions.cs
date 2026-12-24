using GmmPanel.Data;

namespace GmmPanel.Auth;

// Which admin flag each part of the panel needs. The defaults are what the game asks for (GameModeManager's menus,
// css_plugins, the plugins' own commands); panel admins can change them in Site settings, Permissions (panel.json
// "Permissions"), for example to let a moderator group change the hostname. Settings, actions and plugin lists keep their
// own flags (the cfg's "// permission:" and the plugins' commands) and aren't listed here.
public static class PanelPermissions
{
    // Where: the sidebar's names for the places it counts (translated as the sidebar has them); What: what it allows there,
    // when the name doesn't say it. Site settings shows them as "Game · change, set next ..." in the viewer's language
    public sealed record Area(string Id, string Label, string Default, string[] Where, string What = "");

    public static readonly Area[] Areas =
    {
        new("maps", "Maps, modes and votes", Flags.ChangeMap, new[] { "Maps", "Modes" }, "change, set next, random, start a vote"),
        new("warmup", "Warmup", Flags.Cvar, new[] { "Overview" }, "start, schedule and end warmups"),
        new("rotation", "Rotation", Flags.Cvar, new[] { "Rotation" }, "maps, modes and RTV"),
        new("server", "Hostname and team names", Flags.Cvar, new[] { "Overview" }),
        new("plugins", "Load, unload and reload plugins", Flags.Root, new[] { "Plugins" }),
        new("console", "Console", Flags.Rcon, new[] { "Console" }, "any server command"),
        new("matchzy", "MatchZy", Flags.Config, new[] { "MatchZy" }, "matches and practice"),
        new("players", "Live players", Flags.Generic, new[] { "Who's on" }, "with score and ping"),
        new("kick", "Kick", "@css/kick", new[] { "Who's on" }),
        new("message", "Message a player", "@css/chat", new[] { "Who's on" }, "and each player's page"),
        new("chat", "Chat log", "@css/chat", new[] { "Chat log" }, "what players said"),
        new("history", "Player history", Flags.Generic, new[] { "Player history" }, "everyone seen, and each player's page"),
        new("appeals", "Ban appeals", "@css/unban", new[] { "Appeals & reports" }, "read, accept (unban) and reject"),
        new("reports", "Player reports", "@css/kick", new[] { "Appeals & reports" }, "read, claim and close"),
        new("serveradmins", "Server admins", Flags.Generic, new[] { "Server admins" }, "read only")
    };

    // CounterStrikeSharp's own flags, offered in Site settings, Permissions
    public static readonly string[] Choices =
    {
        "@css/generic", "@css/kick", "@css/ban", "@css/unban", "@css/slay", "@css/changemap", "@css/cvar", "@css/config",
        "@css/chat", "@css/vote", "@css/password", "@css/rcon", "@css/cheats", "@css/root"
    };

    // Set once at startup (Program.cs); panel.json is reread when it changes
    public static PanelStore? Store { get; set; }

    public static string Need(string area)
    {
        if (Store?.Current.Permissions.TryGetValue(area, out string? flag) == true && IsFlag(flag))
            return flag;
        return Areas.FirstOrDefault(a => a.Id == area)?.Default ?? Flags.Root;
    }

    public static bool IsFlag(string? flag) =>
        flag is { Length: > 3 and <= 64 } && flag[0] == '@' && flag.IndexOf('/') > 1 && flag.All(c => char.IsAsciiLetterOrDigit(c) || c is '@' or '/' or '_' or '-');
}
