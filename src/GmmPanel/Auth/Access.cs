using System.Collections.Concurrent;
using GmmPanel.Agents;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Auth;

// The admin flags the panel uses: the same ones CounterStrikeSharp, GameModeManager's menus and CS2-SimpleAdmin ask for,
// so someone sees in the panel exactly what they could do in game
public static class Flags
{
    public const string Root = "@css/root";
    public const string Generic = "@css/generic";
    public const string ChangeMap = "@css/changemap";
    public const string Cvar = "@css/cvar";
    public const string Config = "@css/config";
    public const string Rcon = "@css/rcon";
    public const string Vip = "@css/vip";
    public const string Reservation = "@css/reservation";

    // Perks, not staff powers: a player with only these is a player (shown as VIP with @css/vip), never staff
    public static readonly HashSet<string> Perks = new(StringComparer.OrdinalIgnoreCase) { Vip, Reservation };
}

// What one person may do on one server. Panel admins may do everything. Anyone else gets the admin flags and groups that
// server knows for their SteamID (CS2-SimpleAdmin's admins, admins.json, admin_groups.json: CounterStrikeSharp's
// AdminManager, asked through GameModeManager). Nobody else can do anything but look.
public sealed class Access
{
    public static readonly Access Visitor = new(false, false, new HashSet<string>(), new List<string>());

    public Access(bool signedIn, bool panelAdmin, HashSet<string> flags, List<string> groups, int immunity = 0, bool vip = false)
    {
        Vip = vip;
        Immunity = immunity;
        SignedIn = signedIn;
        PanelAdmin = panelAdmin;
        Flags = flags;
        Groups = groups;
    }

    public bool SignedIn { get; }
    public bool PanelAdmin { get; }
    public IReadOnlySet<string> Flags { get; }
    public IReadOnlyList<string> Groups { get; }
    public bool Vip { get; }       // VIPCore has them as a VIP there. Not a flag: it can't open anything in the panel
    public int Immunity { get; }   // On that server: admins can't act on someone with a higher one

    // A flag, or its domain's root (@css/root covers every @css/ flag), as CounterStrikeSharp decides it
    public bool Has(string flag)
    {
        if (PanelAdmin)
            return true;
        if (Flags.Contains(flag))
            return true;
        int slash = flag.IndexOf('/');
        return slash > 0 && Flags.Contains(flag[..slash] + "/root");
    }

    // Staff: any admin flag besides the perks (a VIP's @css/vip or a reserved slot doesn't make them staff)
    public bool IsStaff => PanelAdmin || Flags.Any(f => !Auth.Flags.Perks.Contains(f));

    // A VIP: one of VIPCore's, or @css/vip (from CS2-SimpleAdmin, admins.json or a group such as #vip) and not staff, who show their staff role
    public bool IsVip => !IsStaff && (Vip || Flags.Contains(Auth.Flags.Vip));

    // Manage: GameModeManager's in-game admin pages need these (maps and modes, settings and warmup, rounds, MatchZy)
    public bool CanManage => Has(PanelPermissions.Need("maps")) || Has(PanelPermissions.Need("warmup")) || Has(PanelPermissions.Need("rotation"))
        || Has(PanelPermissions.Need("matchzy")) || Has(Auth.Flags.Cvar) || Has(Auth.Flags.Generic);

    // Admin: server settings (@css/cvar), the console (@css/rcon), plugins (@css/root), or what the Panel page set instead
    public bool CanAdminister => Has(PanelPermissions.Need("server")) || Has(PanelPermissions.Need("console")) || Has(PanelPermissions.Need("plugins"));

    // The name people see: the server's own group ("#moderator" shows as Moderator), else what the flags amount to
    public string RoleName
    {
        get
        {
            if (PanelAdmin || Has(Auth.Flags.Root))
                return "Admin";
            if (!IsStaff)
                return IsVip ? "VIP" : SignedIn ? "Player" : "Visitor";
            if (Groups.Count > 0)
                return Pretty(Groups[0]);
            return Has(Auth.Flags.ChangeMap) || Has(Auth.Flags.Cvar) ? "Admin" : "Moderator";
        }
    }

    // How high the role is (admin, moderator, VIP, player), to show someone's highest across servers
    public int Rank => RoleClass switch { "admin" => 4, "moderator" => 3, "vip" => 2, "player" => 1, _ => 0 };

    // Changes whenever what it allows does, so a page that polls redraws then (the server page)
    public string Stamp => $"{(SignedIn ? "s" : "")}{(PanelAdmin ? "p" : "")}{(Vip ? "v" : "")}{Immunity}|{string.Join(' ', Flags.Order(StringComparer.OrdinalIgnoreCase))}|{string.Join(' ', Groups)}";

    // The colour of the role: admin (red), moderator (orange), VIP (purple), player (blue). A server group's name decides
    // when it says which ("#senior_mod"), else its flags do.
    public string RoleClass
    {
        get
        {
            if (PanelAdmin || Has(Auth.Flags.Root))
                return "admin";
            if (!IsStaff)
                return IsVip ? "vip" : SignedIn ? "player" : "";
            string name = RoleName.ToLowerInvariant();
            if (Groups.Count > 0 && (name.Contains("admin") || name.Contains("owner")))
                return "admin";
            if (Groups.Count > 0 && (name.Contains("mod") || name.Contains("helper") || name.Contains("staff")))
                return "moderator";
            return Has(Auth.Flags.ChangeMap) || Has(Auth.Flags.Cvar) ? "admin" : "moderator";
        }
    }

    private static string Pretty(string group)
    {
        string name = group.TrimStart('#').Replace('_', ' ').Replace('-', ' ').Trim();
        return name.Length == 0 ? "Admin" : char.ToUpperInvariant(name[0]) + name[1..];
    }
}

public sealed class AccessService
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);
    private readonly AgentRegistry _registry;
    private readonly IMemoryCache _cache;
    private readonly Vips _vips;
    // The questions out now, one per person and server: whoever needs that answer meanwhile waits for the same one
    private readonly ConcurrentDictionary<string, Question> _asking = new();

    private sealed record Question(Task<Access> Answer, long Since);

    public AccessService(AgentRegistry registry, IMemoryCache cache, Vips vips)
    {
        _vips = vips;
        _registry = registry;
        _cache = cache;
    }

    // How long a page (quick) waits for a server's answer, counted from when it was asked: "whois" runs on the server's
    // next frame, so this is plenty unless the server is hung
    internal TimeSpan PageWait { get; init; } = TimeSpan.FromSeconds(2);

    // The clock that wait is measured on: the tests move their own by hand
    internal TimeProvider Time { get; init; } = TimeProvider.System;

    // What this person may do on this server. Asks that server at most every 2 minutes; while it's offline, the last answer
    // stands (or none: a player). Panel admins never need asking.
    // quick: for showing a page, which waits at most PageWait. A slow or hung server leaves it with the last answer (or a
    // player's) until its own comes, which is kept as usual. An action (not quick) waits for the server's answer.
    public async Task<Access> ForAsync(PanelUser? user, string? server, bool quick = false)
    {
        if (user == null)
            return Access.Visitor;
        if (server == null ? user.IsPanelAdmin : user.IsServerAdmin(server))
            return Full;
        if (server == null)
            return Player;
        string key = Key(server, user.SteamId);
        if (_cache.TryGetValue(key, out Access? known) && known != null)
            return known;

        Question question = Ask(user, server, key);
        if (!quick)
            return await question.Answer;
        TimeSpan left = PageWait - Time.GetElapsedTime(question.Since);
        if (!question.Answer.IsCompleted && left > TimeSpan.Zero)
            await Task.WhenAny(question.Answer, Task.Delay(left, Time));
        return question.Answer.IsCompleted ? await question.Answer : Stale(user, server) ?? Player;
    }

    // The same on several servers at once (a page that lists them): a slow one holds none of the others up
    public async Task<Dictionary<string, Access>> ForAllAsync(PanelUser? user, IEnumerable<string> servers, bool quick = false)
    {
        var names = servers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Access[] found = await Task.WhenAll(names.Select(server => ForAsync(user, server, quick)));
        var all = new Dictionary<string, Access>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < names.Count; i++)
            all[names[i]] = found[i];
        return all;
    }

    // The question out now for this person on this server, else a new one
    private Question Ask(PanelUser user, string server, string key)
    {
        var answer = new TaskCompletionSource<Access>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mine = new Question(answer.Task, Time.GetTimestamp());
        Question question = _asking.GetOrAdd(key, mine);
        if (question == mine)
            _ = AnswerAsync(user, server, key, mine, answer);
        return question;
    }

    // Only the server's own answer starts the 12 hours: an old one doesn't renew itself, so someone whose admin rights
    // were taken away keeps them 12 hours at most while their server can't be asked
    private async Task AnswerAsync(PanelUser user, string server, string key, Question question, TaskCompletionSource<Access> answer)
    {
        try
        {
            Access? asked = await AskAsync(user, server);
            Access found = asked ?? Stale(user, server) ?? Player;
            // Not kept when it was forgotten meanwhile (their rights changed through the panel): it may be from before
            if (_asking.TryRemove(new KeyValuePair<string, Question>(key, question)))
            {
                if (asked != null)
                    _cache.Set(key + ":last", asked, Kept(TimeSpan.FromHours(12)));
                _cache.Set(key, found, Kept(Fresh));
            }
            answer.SetResult(found);
        }
        catch (Exception error)
        {
            _asking.TryRemove(new KeyValuePair<string, Question>(key, question));
            answer.SetException(error);
        }
    }

    // Without asking: what a page already found this request (the header reads this)
    public Access Cached(PanelUser? user, string? server)
    {
        if (user == null)
            return Access.Visitor;
        if (server == null ? user.IsPanelAdmin : user.IsServerAdmin(server))
            return Full;
        if (server != null && _cache.TryGetValue(Key(server, user.SteamId), out Access? known) && known != null)
            return known;
        return Stale(user, server) ?? Player;
    }

    // The same, or null when nothing is known (not asked in 12 hours): for the bell, which never asks
    public Access? Known(PanelUser user, string server) =>
        user.IsServerAdmin(server) ? Full
        : _cache.TryGetValue(Key(server, user.SteamId), out Access? known) && known != null ? known : Stale(user, server);

    // Forget what's known about someone (after their admin rights changed through the panel), and what's being asked now
    public void Forget(string steamId)
    {
        _vips.Forget(steamId);
        foreach (ServerView view in _registry.All())
        {
            _asking.TryRemove(Key(view.Name, steamId), out _);
            _cache.Remove(Key(view.Name, steamId));
            _cache.Remove(Key(view.Name, steamId) + ":last");
        }
    }

    // The shared cache has a size (Program.cs): each answer counts 1, and stays over Steam's pictures when it fills up
    private static MemoryCacheEntryOptions Kept(TimeSpan time) => new() { Size = 1, Priority = CacheItemPriority.High, AbsoluteExpirationRelativeToNow = time };

    private static Access Full => new(true, true, new(), new());
    private static Access Player => new(true, false, new(), new());

    private Access? Stale(PanelUser user, string? server) =>
        server != null && _cache.TryGetValue(Key(server, user.SteamId) + ":last", out Access? last) ? last : null;

    private static string Key(string server, string steamId) => $"access:{server.ToLowerInvariant()}:{steamId}";

    // GameModeManager's "whois": the flags and groups CounterStrikeSharp's AdminManager has for that SteamID on that server.
    private async Task<Access?> AskAsync(PanelUser user, string server)
    {
        ServerView? view = _registry.Find(server);
        AgentConnection? connection = view?.Connection;
        if (connection == null || view?.Status == null)
            return null;

        CommandResult who = await connection.RunAsync("whois", new() { ["steamid"] = user.SteamId }, user.SteamId, user.Name);
        if (!who.Ok)
            return null;   // An older GameModeManager without whois: a player
        var row = who.Data?.Rows.FirstOrDefault();
        var flags = Split(row?.GetValueOrDefault("flags"));
        var groups = Split(row?.GetValueOrDefault("groups")).ToList();
        int immunity = Number(row?.GetValueOrDefault("immunity"));
        var access = new Access(true, false, flags, groups, immunity);
        // Staff show their staff role, so only a player's VIP is asked for
        return access.IsStaff || await _vips.ForAsync(view, user.SteamId) == null ? access : new Access(true, false, flags, groups, immunity, vip: true);
    }

    // Someone's immunity on a server, asked now. Null when the server can't say.
    public static async Task<int?> ImmunityAsync(AgentConnection connection, string steamId, PanelUser asking)
    {
        CommandResult who = await connection.RunAsync("whois", new() { ["steamid"] = steamId }, asking.SteamId, asking.Name);
        return who.Ok && who.Data?.Rows.FirstOrDefault() is { } row ? Number(row.GetValueOrDefault("immunity")) : null;
    }

    private static int Number(string? text) => int.TryParse(text, out int number) ? number : 0;

    private static HashSet<string> Split(string? text) =>
        (text ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
