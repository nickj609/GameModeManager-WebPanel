using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.RateLimiting;
using GmmPanel.Auth;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Agents;

// The Skins page's link to the servers' WeaponPaints: GameModeManager reads and saves them (its Panel.SkinPicker). It isn't a
// staff command, so it doesn't go through CommandService and its admin flags: anyone signed in, for themselves only. The
// server takes the player from adminSteamId, which is always the signed-in person here; no argument names a player.
public sealed class Skins
{
    public const string Source = "weaponpaints";

    // WeaponPaints' own pictures: the only place a picture may come from, here and in the page's CSP (SecurityHeaders.cs)
    public const string Pictures = "https://raw.githubusercontent.com/Nereziel/cs2-WeaponPaints/";

    private readonly AgentRegistry _registry;
    private readonly MemoryCache _items = new(new MemoryCacheOptions { SizeLimit = 500 });
    private readonly Asking<CommandResult> _asking = new(keepLate: result => result.Ok);
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(user =>
        RateLimitPartition.GetFixedWindowLimiter(user, _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    public Skins(AgentRegistry registry)
    {
        _registry = registry;
    }

    // The connected servers with the skin picker, by name, but one whose Panel.Allow leaves out skins (it would refuse them)
    private List<string> Servers(PanelUser user) => _registry.All()
        .Where(v => v.Online && user.CanUse(v.Name) && v.Status?.Data?.Any(d => d.Id == Source && d.Available) == true
            && GmmPanel.Commands.ServerAllow.Takes(v.Connection?.Hello, "skins"))
        .Select(v => v.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

    public bool Offered(PanelUser user) => Servers(user).Count > 0;

    // What WeaponPaints' row on a server's Plugins says about Skins; null when the server sends nothing about it. Differs are the
    // other servers whose WeaponPaints uses another database, where a pick made while one is offline would be missed
    public sealed record ServerState(bool Ready, string? Reason, List<string> Differs);

    public ServerState? State(PanelUser user, string server)
    {
        if (Find(_registry.Find(server)) is not { } own)
            return null;
        var differs = !own.Available || own.Database == null ? new List<string>() : _registry.All()
            .Where(v => v.Online && user.CanUse(v.Name) && Find(v) is { Available: true, Database: not null } other && other.Database != own.Database)
            .Select(v => v.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        return new ServerState(own.Available, own.Reason, differs);

        static DataSource? Find(ServerView? view) => view?.Status?.Data?.FirstOrDefault(d => d.Id == Source);
    }

    // Every weapon, knife and pair of gloves, with what the player has on it. It isn't kept, but a page opened again while the
    // answer is still on its way (Waiting.Page was over first) waits for that one, or gets it if it came meanwhile, so a slow
    // server gets there too
    public Task<CommandResult> LoadoutAsync(PanelUser user) => _asking.Ask(user.SteamId, () => ReadAsync(user, new() { ["view"] = "loadout" }));

    // One weapon's finishes: the same for everyone, so kept ten minutes
    public async Task<CommandResult> ItemsAsync(PanelUser user, int weapon)
    {
        if (_items.TryGetValue(weapon, out CommandResult? kept) && kept != null)
            return kept;
        CommandResult result = await ReadAsync(user, new() { ["view"] = "items", ["weapon"] = weapon.ToString() });
        if (result.Ok)
            _items.Set(weapon, result, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10) });
        return result;
    }

    // A page of stickers or charms by name, kept ten minutes too. kind: "stickers" or "charms"
    public async Task<CommandResult> ExtrasAsync(PanelUser user, string kind, string search, int page)
    {
        var key = (kind, search.ToLowerInvariant(), page);
        if (_items.TryGetValue(key, out CommandResult? kept) && kept != null)
            return kept;
        CommandResult result = await ReadAsync(user, new() { ["view"] = kind, ["search"] = search, ["page"] = page.ToString() });
        if (result.Ok)
            _items.Set(key, result, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10) });
        return result;
    }

    // Skins are for all servers. WeaponPaints usually shares one database between them, so each database is written once:
    // through the server the player is on (it loads their skins again there), else the next that answers. Servers whose
    // database isn't known (an older GameModeManager) are each written, one after another, as two of them may share one and
    // must never write the same rows at once. The databases go in parallel, all within Deadline, so a hung server can't keep
    // the page waiting. Missed: the servers whose database didn't get it.
    public async Task<(CommandResult Result, List<string> Missed)> SaveAsync(PanelUser user, Dictionary<string, string> skin)
    {
        if (Allowed(user) is { } busy)
            return (busy, new List<string>());
        var (databases, unknown) = Plan(user);
        var saved = new ConcurrentDictionary<string, CommandResult>(StringComparer.OrdinalIgnoreCase);
        var refused = new ConcurrentDictionary<string, CommandResult>(StringComparer.OrdinalIgnoreCase);
        long started = Stopwatch.GetTimestamp();
        bool InTime() => Stopwatch.GetElapsedTime(started) < Deadline;

        // Servers in turn: each = every one is written; else the first to save it counts for all of them (one database)
        async Task InTurnAsync(List<string> servers, bool each)
        {
            foreach (string server in servers)
            {
                if (!InTime())
                    return;
                CommandResult result = await SendAsync(user, server, "skin_set", skin);
                if (!result.Ok)
                    refused[server] = result;
                else if (each)
                    saved[server] = result;
                else
                {
                    foreach (string shared in servers)
                        saved[shared] = result;
                    return;
                }
            }
        }

        Task all = Task.WhenAll(databases.Select(servers => InTurnAsync(servers, each: false)).Append(InTurnAsync(unknown, each: true)));
        await Task.WhenAny(all, Task.Delay(Deadline));
        _asking.Forget(user.SteamId);   // A loadout asked for before this

        var every = databases.SelectMany(servers => servers).Concat(unknown).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        CommandResult? answer = every.Select(server => saved.GetValueOrDefault(server)).FirstOrDefault(r => r != null)
            ?? every.Select(server => refused.GetValueOrDefault(server)).FirstOrDefault(r => r != null);
        return (answer ?? new CommandResult(false, Unavailable), every.Where(server => !saved.ContainsKey(server)).ToList());
    }

    // How long a save may take in all: well under the 100 s a proxy such as Cloudflare waits for the page
    internal TimeSpan Deadline { get; init; } = TimeSpan.FromSeconds(25);

    // Where a save goes: a list per database (the server the player is on first, then by name), and the servers whose
    // database isn't known, by name
    internal (List<List<string>> Databases, List<string> Unknown) Plan(PanelUser user)
    {
        var servers = Servers(user);
        string? on = servers.FirstOrDefault(server => _registry.Find(server)?.Status?.Roster?.Any(p => p.SteamId == user.SteamId) == true);
        var databases = servers.Where(server => Database(server) != null)
            .GroupBy(server => Database(server)!, StringComparer.Ordinal)
            .Select(group => group.OrderBy(server => server == on ? 0 : 1).ThenBy(server => server, StringComparer.OrdinalIgnoreCase).ToList())
            .OrderBy(group => group[0], StringComparer.OrdinalIgnoreCase)
            .ToList();
        return (databases, servers.Where(server => Database(server) == null).ToList());
    }

    // WeaponPaints' database on that server, as a hash (null: not sent, from an older GameModeManager)
    private string? Database(string server) =>
        _registry.Find(server)?.Status?.Data?.FirstOrDefault(d => d.Id == Source)?.Database is { Length: > 0 } database ? database : null;

    // Many skins in one save (a loadout). replace: "t", "ct" or "both", put back to their own look first; empty keeps the rest.
    // The result's Output is how many the server doesn't have.
    public Task<(CommandResult Result, List<string> Missed)> SaveAllAsync(PanelUser user, List<Dictionary<string, string>> skins, string replace) =>
        SaveAsync(user, new() { ["skins"] = JsonSerializer.Serialize(skins), ["replace"] = replace });

    public static string Picture(string? url) => url?.StartsWith(Pictures, StringComparison.Ordinal) == true ? url : "";

    private const string Unavailable = "Skins can't be changed right now.";

    // From the first server that answers
    private async Task<CommandResult> ReadAsync(PanelUser user, Dictionary<string, string> args)
    {
        if (Allowed(user) is { } busy)
            return busy;
        return await Waiting.FirstAsync(Servers(user).OrderBy(server => _registry.Find(server) is not { } view || ServerNote.MayNotAnswer(view))
            .Select(server => (Func<Task<CommandResult>>)(() => SendAsync(user, server, "skins", args)))) ?? new CommandResult(false, Unavailable);
    }

    private CommandResult? Allowed(PanelUser user)
    {
        using RateLimitLease lease = _limiter.AttemptAcquire(user.SteamId);
        return lease.IsAcquired ? null : new CommandResult(false, "Too many requests. Wait a moment.");
    }

    private async Task<CommandResult> SendAsync(PanelUser user, string server, string name, Dictionary<string, string> args) =>
        _registry.Find(server)?.Connection is { } connection ? await connection.RunAsync(name, args, user.SteamId, user.Name) : new CommandResult(false, Unavailable);
}
