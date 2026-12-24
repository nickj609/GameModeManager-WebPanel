using GmmPanel.Agents;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// CS2-SimpleAdmin's bans and mutes, for everyone, so players can see why someone was banned. Shown while a connected server
// reads SimpleAdmin's database; linked in the footer unless the owner moves it (Site settings, Pages).
public class BansModel : PublicListModel
{
    public BansModel(PublicData data) : base(data)
    {
    }

    public override (string Id, string Source, string List, string Label)[] Lists { get; } =
    {
        ("bans", "simpleadmin", "bans", "Bans"),
        ("mutes", "simpleadmin", "mutes", "Mutes & gags")
    };

    // Both under one tab, picked beside the search
    public override string Tab((string Id, string Source, string List, string Label) list) => "Bans and mutes";

    public override string Path => "/bans";
    public override string PageId => "bans";
    public override string Heading => "Bans and mutes";
    // With ban appeals on, the line points to them (on My profile) rather than to Discord, and the viewer's own active ban has
    // an Appeal button, as FACEIT's and Steam's ban pages lead to theirs
    public override string Note => FeatureOn("appeals") ? "Bans and mutes on all our servers." : "Bans and mutes on all our servers. Think a ban is wrong? Ask an admin on the server's Discord.";
    public override (string Text, string Href)? NoteLink => FeatureOn("appeals") ? ("Appeal a ban", "/profile#tickets") : null;
    public override string? AppealFor => Current.Id == "bans" && FeatureOn("appeals") ? Viewer?.SteamId : null;

    // No connected server reads SimpleAdmin's database: the page says so (as Store and Skins do) rather than "not found"
    public override string? NoneOffered => "No connected server has bans right now.";
    public override string Empty => Current.Id == "mutes" ? "No mutes or gags." : "No bans.";
}
