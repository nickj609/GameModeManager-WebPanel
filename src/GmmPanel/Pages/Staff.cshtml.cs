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

    public sealed record Member(string SteamId, string Name, string Role, string RoleClass, int Rank, int Immunity = 0);

    public List<Member> Members { get; private set; } = new();

    // As Discord's member list: one group per role under its name, the highest first
    public List<(string Role, List<Member> Members)> Groups => Group(Members);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!FeatureOn("staff"))
            return NotFound();
        PanelData data = _store.Current;
        var servers = data.Servers.Select(s => s.Name).ToList();
        var people = _prefs.ListedStaff().Take(Max).ToList();
        // Their Steam pictures and names (waited on for up to 1.5 s, as on Bans), and everyone's rights meanwhile (a page waits
        // at most 2 s for a slow server)
        var pictures = people.Where(id => _steam.KnownAvatar(id) == null).Take(25).Select(id => _steam.AvatarAsync(id)).ToList();
        var rights = await Task.WhenAll(people.Select(async id =>
        {
            PanelUser user = PanelUser.ForTask(id, id, _store);
            return user.IsPanelAdmin ? await _rights.ForAsync(user, null, quick: true)
                : (await _rights.ForAllAsync(user, servers.Where(user.CanUse), quick: true)).Values.OrderByDescending(a => a.Rank).FirstOrDefault() ?? Access.Visitor;
        }));
        if (pictures.Count > 0)
            await Task.WhenAny(Task.WhenAll(pictures), Task.Delay(1500));
        // Their Steam name, else the name the owner gave them, else the one our servers saw
        string Name(string id) => _steam.KnownName(id) is { Length: > 0 } steam ? steam
            : data.Admins.FirstOrDefault(a => a.SteamId == id)?.Name is { Length: > 0 } own ? own
            : _history.Player(id)?.Name is { Length: > 0 } seen ? seen : id;
        Members = Pick(people.Select((id, i) => (id, Name(id), rights[i])));
        return Page();
    }

    // Who's listed: only staff (panel admins, and admins and moderators by their flags), highest role first, then by name
    public static List<Member> Pick(IEnumerable<(string SteamId, string Name, Access Best)> people) => people
        .Where(p => p.Best.IsStaff)
        .Select(p => new Member(p.SteamId, p.Name, p.Best.RoleName, p.Best.RoleClass, p.Best.Rank, p.Best.Immunity))
        .OrderByDescending(m => m.Rank).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

    // Each role's members (in name order, as Pick leaves them); roles by rank (admin, then moderator), then by their most
    // immune member (a server group such as #owner over #admin), then by name
    public static List<(string Role, List<Member> Members)> Group(IEnumerable<Member> members) => members
        .GroupBy(m => m.Role, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Max(m => m.Rank)).ThenByDescending(g => g.Max(m => m.Immunity)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => (g.First().Role, g.ToList())).ToList();

    public string? Avatar(string steamId) => _steam.KnownAvatar(steamId);

    // The server they're on now, else when our servers last saw them, as their public profile shows it: only while public
    // profiles are on and theirs shows "Servers and last seen"
    public string? Playing(string steamId) => Seen(steamId) && _history.OnlineNow(steamId) is { } now ? ServerNames.Label(now.Server) : null;
    public DateTimeOffset? LastSeen(string steamId) => Seen(steamId) ? _history.Player(steamId)?.LastSeen : null;
    private bool Seen(string steamId) => FeatureOn("profiles") && _prefs.Shows(steamId, "servers");
}
