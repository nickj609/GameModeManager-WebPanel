using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// The public Staff page (Site settings, Features: Staff page, off by default): the panel admins and moderators who chose to
// be listed on My profile (off until they do), each with their Steam picture, name and highest role on any server. Someone
// who stopped being staff drops off by themselves, as their rights are asked as on every page (cached 2 minutes)
[EnableRateLimiting("public")]
public class StaffModel : PanelPage
{
    // The most a page lists, and asks servers about
    public const int Max = 60;

    private readonly PanelStore _store;
    private readonly UserPrefs _prefs;
    private readonly AccessService _rights;
    private readonly SteamProfile _steam;
    private readonly History _history;

    public StaffModel(PanelStore store, UserPrefs prefs, AccessService rights, SteamProfile steam, History history)
    {
        _store = store;
        _prefs = prefs;
        _rights = rights;
        _steam = steam;
        _history = history;
    }

    public sealed record Member(string SteamId, string Name, string Role, string RoleClass, int Rank);

    public List<Member> Members { get; private set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        if (!FeatureOn("staff"))
            return NotFound();
        PanelData data = _store.Current;
        var servers = data.Servers.Select(s => s.Name).ToList();
        var people = _prefs.ListedStaff().Take(Max).Select(id => (Id: id, Name: data.Admins.FirstOrDefault(a => a.SteamId == id)?.Name is { Length: > 0 } own ? own
            : _history.Player(id)?.Name is { Length: > 0 } seen ? seen : _steam.KnownName(id) ?? id)).ToList();
        // Everyone's rights at once (a page waits at most 2 s for a slow server), and their Steam pictures meanwhile
        var pictures = people.Where(p => _steam.KnownAvatar(p.Id) == null).Take(25).Select(p => _steam.AvatarAsync(p.Id)).ToList();
        var rights = await Task.WhenAll(people.Select(async p =>
        {
            PanelUser user = PanelUser.ForTask(p.Id, p.Name, _store);
            Access best = user.IsPanelAdmin ? await _rights.ForAsync(user, null, quick: true)
                : (await _rights.ForAllAsync(user, servers.Where(user.CanUse), quick: true)).Values.OrderByDescending(a => a.Rank).FirstOrDefault() ?? Access.Visitor;
            return (p.Id, p.Name, best);
        }));
        if (pictures.Count > 0)
            await Task.WhenAny(Task.WhenAll(pictures), Task.Delay(1500));
        Members = Pick(rights);
        return Page();
    }

    // Who's listed: only staff (panel admins, and admins and moderators by their flags), highest role first, then by name
    public static List<Member> Pick(IEnumerable<(string SteamId, string Name, Access Best)> people) => people
        .Where(p => p.Best.IsStaff)
        .Select(p => new Member(p.SteamId, p.Name, p.Best.RoleName, p.Best.RoleClass, p.Best.Rank))
        .OrderByDescending(m => m.Rank).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public string? Avatar(string steamId) => _steam.KnownAvatar(steamId);
}
