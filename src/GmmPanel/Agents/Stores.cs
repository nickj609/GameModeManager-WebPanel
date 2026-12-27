using System.Threading.RateLimiting;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Agents;

// The Store page's link to the servers' cs2-store, through GameModeManager (its Panel.Store). As with Skins, anyone signed in
// and only for themselves: the server takes the player from adminSteamId. Unlike Skins it happens on one server, the one
// they're playing on, because the store keeps a player's credits in memory while they're there.
public sealed class Stores
{
    public const string Source = "store";

    private readonly AgentRegistry _registry;
    private readonly History _history;
    private readonly Asking<CommandResult> _asking = new(keepLate: result => result.Ok);
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(user =>
        RateLimitPartition.GetFixedWindowLimiter(user, _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    public Stores(AgentRegistry registry, History history)
    {
        _registry = registry;
        _history = history;
    }

    // One server for each store (servers that share its database share the store), the one they're on first. Not one whose
    // Panel.Allow leaves out the store: it would refuse it
    public List<string> Servers(PanelUser user)
    {
        string? on = _history.OnlineNow(user.SteamId)?.Server;
        return _registry.All()
            .Select(v => (v.Name, v.Online, Data: v.Status?.Data?.FirstOrDefault(d => d.Id == Source), Takes: GmmPanel.Commands.ServerAllow.Takes(v.Connection?.Hello, "store")))
            .Where(v => v.Online && user.CanUse(v.Name) && v.Data?.Available == true && v.Takes)
            .OrderByDescending(v => v.Name.Equals(on, StringComparison.OrdinalIgnoreCase)).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .DistinctBy(v => v.Data!.Database ?? v.Name).Select(v => v.Name).ToList();
    }

    // What a server's Plugins says about the Store; null when the server sends nothing about it
    public (bool Ready, string? Reason)? State(string server) =>
        _registry.Find(server)?.Status?.Data?.FirstOrDefault(d => d.Id == Source) is { } data ? (data.Available, data.Reason) : null;

    // It isn't kept, but a page opened again while the answer is still on its way (Waiting.Page was over first) waits for
    // that one, or gets it if it came meanwhile, so a slow server gets there too
    public Task<CommandResult> ReadAsync(PanelUser user, string server) => _asking.Ask(Key(user, server), () => SendAsync(user, server, "store", new()));

    // action: buy, equip, unequip or sell
    public async Task<CommandResult> DoAsync(PanelUser user, string server, string action, string item)
    {
        CommandResult result = await SendAsync(user, server, "store_do", new() { ["action"] = action, ["item"] = item });
        _asking.Forget(Key(user, server));   // Asked for before this
        return result;
    }

    private static string Key(PanelUser user, string server) => $"{user.SteamId}|{server}";

    private async Task<CommandResult> SendAsync(PanelUser user, string server, string name, Dictionary<string, string> args)
    {
        using RateLimitLease lease = _limiter.AttemptAcquire(user.SteamId);
        if (!lease.IsAcquired)
            return new CommandResult(false, "Too many requests. Wait a moment.");
        return _registry.Find(server)?.Connection is { } connection ? await connection.RunAsync(name, args, user.SteamId, user.Name)
            : new CommandResult(false, "The store isn't available on this server right now.");
    }
}
