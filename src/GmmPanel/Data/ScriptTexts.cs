namespace GmmPanel.Data;

// panel.js's and staff.js's words: their t("...") and tn(n, "...", "..."). The page gets their translations in its language
// (Lang.Script, in meta name="i18n"), so a text either script shows must be listed here too. LangTool links this file: its
// check finds a t() or tn() in either script that isn't here, and asks every language for these texts and the plurals' forms.
public static class ScriptTexts
{
    public static readonly string[] Texts =
    {
        "Too many requests. Wait a moment.", "You're signed out. Reload the page.", "You don't have access to that anymore. Reload the page.", "That didn't work ({0}). Reload the page and try again.", "Copied",
        "Are you sure?", "Cancel", "Yes", "{0}?", "Turn on sv_cheats?", "Turn it on", "Save to GameModeManager.json?", "Schedule it", "Save it",
        "{0} for {1}?", "{0} permanently?",
        "It also writes the change into GameModeManager.json on each ticked server, so it lasts after a restart. The file's comments go. A copy from before the panel's first change is kept as GameModeManager.json.before-panel.bak. A deploy that uploads its own GameModeManager.json replaces it.",
        "{0} turns on sv_cheats. Every player can use cheat commands like noclip and god mode until it's turned off.",
        "Setting changed", "After a restart", "Restart now", "Restart later", "Replay round",
        "End round", "Restart match", "Next round", "Apply it sooner", "Wait", "Undo", "Applies", "On", "Off", "OK",
        "Cleared.", "Nothing to copy.", "Couldn't copy.", "Couldn't clear.", "Default", "video", "yours",
        "How long", "Unit", "Permanent", "Save", "Add", "Replace", "{0} has {1} left.", "Current", "Upgrade", "Downgrade", "Sections",
        "Task", "Setting", "Message", "Command", "Servers", "All servers", "Skips", "Empty servers", "When empty",
        "Close", "Search", "Reconnecting…", "Can't reach the panel. Check your connection.", "The panel didn't answer. Try again.", "Offline"
    };

    // The one-form and the plural, as Lang.N takes them; tn() picks the form for the count
    public static readonly (string One, string Many)[] Plurals =
    {
        ("minute", "minutes"), ("hour", "hours"), ("day", "days"), ("week", "weeks"), ("month", "months"), ("year", "years"),
        ("{0} of {1} server", "{0} of {1} servers"), ("{0} {1} player?", "{0} {1} players?"), ("{0} result", "{0} results"), ("{0} player", "{0} players")
    };
}
