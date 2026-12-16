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
    public override string Note => "From CS2-SimpleAdmin, shared by every server. Think a ban is wrong? Ask an admin on the server's Discord.";

    protected override IActionResult? Instead() => Lists.Any(Offered) ? null : NotFound();
}
