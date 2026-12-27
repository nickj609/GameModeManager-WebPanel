using GmmPanel.Auth;
using GmmPanel.Commands;

namespace GmmPanel.Pages;

// One message as the pages show it (_Message): a report or appeal, a comment on it, a reply, or a staff note. SteamId null:
// the writer isn't named (players see staff's answers as "Staff").
public sealed record Message(string? SteamId, string Name, DateTimeOffset At, string Text)
{
    // Nobody's: whoever wrote it had their data deleted since (PlayerData)
    public string Name { get; init; } = Name.Length > 0 ? Name : Data.Lang.T("Deleted player");
    public string? Tag { get; init; }                    // Beside the name: who can read it
    public string TagClass { get; init; } = "off";
    private readonly bool _link;
    public bool Link { get => _link && !string.IsNullOrEmpty(SteamId); init => _link = value; }   // The name opens their player page (staff pages)
    public (string Url, string Id)? Delete { get; init; }

    // The writers' Steam pictures that aren't known yet, waited on for up to 1.5 s (as in _Rows); later ones show next time
    public static async Task LoadPicturesAsync(SteamProfile steam, IEnumerable<string> steamIds)
    {
        var missing = steamIds.Distinct().Where(id => CommandCatalog.IsSteamId(id) && steam.KnownAvatar(id) == null).Take(25).Select(id => steam.AvatarAsync(id)).ToList();
        if (missing.Count > 0)
            await Task.WhenAny(Task.WhenAll(missing), Task.Delay(1500));
    }
}
