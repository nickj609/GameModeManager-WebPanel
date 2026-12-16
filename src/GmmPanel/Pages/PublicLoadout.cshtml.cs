using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// One saved loadout, for anyone (/u/<SteamID64>/loadout/<id>), opened from the player's public profile and gone when that's
// hidden, or leaves loadouts out. From what was saved alone, so no server has to be connected. Its owner changes it on Skins.
[EnableRateLimiting("public")]
public class PublicLoadoutModel : PanelPage
{
    private readonly Loadouts _loadouts;
    private readonly UserPrefs _prefs;
    private readonly History _history;
    private readonly SteamProfile _steam;

    public PublicLoadoutModel(Loadouts loadouts, UserPrefs prefs, History history, SteamProfile steam)
    {
        _loadouts = loadouts;
        _prefs = prefs;
        _history = history;
        _steam = steam;
    }

    [BindProperty(SupportsGet = true)]
    public string SteamId { get; set; } = "";

    public string Name { get; private set; } = "";
    public bool Own => Viewer?.SteamId == SteamId;
    public List<Loadouts.Loadout> Saved { get; private set; } = new();
    public Loadouts.Loadout Open { get; private set; } = null!;

    public IActionResult OnGet(string id)
    {
        if (!CommandCatalog.IsSteamId(SteamId) || !FeatureOn("profiles") || !FeatureOn("skins") || (!_prefs.Shows(SteamId, "loadouts") && !Own))
            return NotFound();
        Saved = _loadouts.Of(SteamId);
        if (Saved.FirstOrDefault(l => l.Id == id) is not { } open)
            return NotFound();
        Open = open;
        Name = _history.Player(SteamId)?.Name is { Length: > 0 } seen ? seen : _steam.KnownName(SteamId) ?? SteamId;
        return Page();
    }
}
