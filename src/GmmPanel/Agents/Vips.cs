using System.Globalization;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Agents;

// Someone's VIP from VIPCore, as their server's GameModeManager reads it: for their VIP tag, My profile and the VIP page.
// Staff's list of them is a Moderate tab. Off until the owner turns VIP on (Site settings, Features).
public sealed class Vips
{
    public const string Source = "vipcore";
    public const string ListId = "vips";

    private readonly AgentRegistry _registry;
    private readonly PanelStore _store;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 5000 });

    public Vips(AgentRegistry registry, PanelStore store)
    {
        _registry = registry;
        _store = store;
    }

    public sealed record Vip(string Group, DateTimeOffset? Ends);   // No end: permanent

    public bool On => Features.On(_store.Current, "vip");

    // Staff's list covers every server, so it's read through one that can: the chosen one when it has VIPCore, else the first
    // by name. Null: VIP is off, or none of their servers has VIPCore
    public (string Server, DataSource Data)? Through(PanelUser user, string? chosen)
    {
        if (!On)
            return null;
        var found = _registry.All().Where(v => user.CanUse(v.Name)).Select(v => (View: v, Data: v.Status?.Data?.FirstOrDefault(d => d.Id == Source))).Where(v => v.Data != null)
            .OrderByDescending(v => v.View.Online && v.Data!.Available).ThenByDescending(v => v.View.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase))
            .ThenBy(v => v.View.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (found.Data == null)
            return null;
        return (found.View.Name, found.View.Online ? found.Data : new DataSource { Id = Source, Name = found.Data.Name, Lists = found.Data.Lists,
            Reason = "No server with VIPCore is connected: this list comes back when one is." });
    }

    // On one server, kept a minute. Null: not a VIP there, or it can't say
    public async Task<Vip?> ForAsync(ServerView? view, string steamId)
    {
        if (!On || view?.Connection is not { } connection || view.Status?.Data?.Any(d => d.Id == Source && d.Available && d.Lists.Any(l => l.Id == ListId)) != true)
            return null;
        string key = Key(view.Name, steamId);
        if (!_cache.TryGetValue(key, out Vip? vip))
        {
            CommandResult result = await connection.RunAsync("query", new() { ["source"] = Source, ["list"] = ListId, ["search"] = steamId, ["page"] = "1" }, "", "VIP status");
            var row = result.Data?.Rows.FirstOrDefault(r => r.GetValueOrDefault("steamid") == steamId);
            vip = row == null ? null : new Vip(row.GetValueOrDefault("group") ?? "",
                long.TryParse(row.GetValueOrDefault("ends.at"), NumberStyles.None, CultureInfo.InvariantCulture, out long ends) ? DateTimeOffset.FromUnixTimeSeconds(ends) : null);
            _cache.Set(key, vip, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(result.Ok ? 60 : 10) });
        }
        return vip?.Ends is { } end && end <= DateTimeOffset.UtcNow ? null : vip;
    }

    // Every VIP they have, with the servers it's on (VIPCore shares one between servers with the same ServerId)
    public async Task<List<(Vip Vip, List<string> Servers)>> OfAsync(PanelUser user)
    {
        var found = new List<(string Server, Vip Vip)>();
        if (On)
            foreach (ServerView view in _registry.All().Where(v => v.Online && user.CanUse(v.Name)).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
                if (await ForAsync(view, user.SteamId) is { } vip)
                    found.Add((view.Name, vip));
        // One tile per tier and end day: each server's VIPCore keeps its own end time, seconds or minutes apart for one purchase.
        // The earliest end is shown, so it never says longer than any server gives
        return found.GroupBy(f => (Group: f.Vip.Group.ToLowerInvariant(), Day: f.Vip.Ends?.UtcDateTime.Date))
            .Select(g => (g.OrderBy(f => f.Vip.Ends).First().Vip, g.Select(f => f.Server).ToList())).ToList();
    }

    // After staff changed it
    public void Forget(string steamId)
    {
        foreach (ServerView view in _registry.All())
            _cache.Remove(Key(view.Name, steamId));
    }

    private static string Key(string server, string steamId) => $"{server.ToLowerInvariant()}:{steamId}";
}
