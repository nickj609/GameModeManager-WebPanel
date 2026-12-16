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
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(user =>
        RateLimitPartition.GetFixedWindowLimiter(user, _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    public Skins(AgentRegistry registry)
    {
        _registry = registry;
    }

    // The connected servers with the skin picker, by name
    private List<string> Servers(PanelUser user) => _registry.All()
        .Where(v => v.Online && user.CanUse(v.Name) && v.Status?.Data?.Any(d => d.Id == Source && d.Available) == true)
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

    // Every weapon, knife and pair of gloves, with what the player has on it
    public Task<CommandResult> LoadoutAsync(PanelUser user) => ReadAsync(user, new() { ["view"] = "loadout" });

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

    // Skins are for all servers: WeaponPaints usually shares one database between them, and where it doesn't this keeps them
    // the same. Every server is told, as each also loads the player's skins again if they're on it. One after another, so two
    // servers never write the same rows at once. Missed: the servers that didn't save it.
    public async Task<(CommandResult Result, List<string> Missed)> SaveAsync(PanelUser user, Dictionary<string, string> skin)
    {
        CommandResult? saved = null, refused = null;
        var missed = new List<string>();
        if (Allowed(user) is { } busy)
            return (busy, missed);
        foreach (string server in Servers(user))
        {
            CommandResult result = await SendAsync(user, server, "skin_set", skin);
            if (result.Ok)
                saved ??= result;
            else
            {
                refused ??= result;
                missed.Add(server);
            }
        }
        return (saved ?? refused ?? new CommandResult(false, Unavailable), missed);
    }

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
        CommandResult? refused = null;
        foreach (string server in Servers(user))
        {
            CommandResult result = await SendAsync(user, server, "skins", args);
            if (result.Ok)
                return result;
            refused ??= result;
        }
        return refused ?? new CommandResult(false, Unavailable);
    }

    private CommandResult? Allowed(PanelUser user)
    {
        using RateLimitLease lease = _limiter.AttemptAcquire(user.SteamId);
        return lease.IsAcquired ? null : new CommandResult(false, "Too many requests. Wait a moment.");
    }

    private async Task<CommandResult> SendAsync(PanelUser user, string server, string name, Dictionary<string, string> args) =>
        _registry.Find(server)?.Connection is { } connection ? await connection.RunAsync(name, args, user.SteamId, user.Name) : new CommandResult(false, Unavailable);
}
