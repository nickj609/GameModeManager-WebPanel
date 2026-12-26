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
    private readonly Asking<Answer> _asking = new();
    private readonly Asking<Dictionary<string, int>?> _counting = new();

    // What a server said about someone: their VIP there (null: none), and whether it answered at all
    private sealed record Answer(bool Told, Vip? Vip);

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
            Reason = Lang.T("No server with VIPCore is connected. This list comes back when one is.") });
    }

    private static bool Offers(ServerView? view) => view?.Connection != null
        && view.Status?.Data?.Any(d => d.Id == Source && d.Available && d.Lists.Any(l => l.Id == ListId)) == true;

    // Whether a connected server can say who's a VIP
    public bool Ready => On && _registry.All().Any(Offers);

    // On one server, kept a minute. Null: not a VIP there, or it can't say
    public async Task<Vip?> ForAsync(ServerView? view, string steamId) => (await AskAsync(view, steamId)).Vip;

    private async Task<Answer> AskAsync(ServerView? view, string steamId)
    {
        if (!On || !Offers(view) || view!.Connection is not { } connection)
            return new Answer(false, null);
        string key = Key(view.Name, steamId);
        if (!_cache.TryGetValue(key, out Answer? answer) || answer == null)
            answer = await _asking.Ask(key, async () =>
            {
                CommandResult result = await connection.RunAsync("query", new() { ["source"] = Source, ["list"] = ListId, ["search"] = steamId, ["page"] = "1" }, "", "VIP status");
                var row = result.Data?.Rows.FirstOrDefault(r => r.GetValueOrDefault("steamid") == steamId);
                var said = new Answer(result.Ok, row == null ? null : new Vip(row.GetValueOrDefault("group") ?? "",
                    long.TryParse(row.GetValueOrDefault("ends.at"), NumberStyles.None, CultureInfo.InvariantCulture, out long ends) ? DateTimeOffset.FromUnixTimeSeconds(ends) : null));
                _cache.Set(key, said, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(result.Ok ? 60 : 10) });
                return said;
            });
        return answer.Vip?.Ends is { } end && end <= DateTimeOffset.UtcNow ? answer with { Vip = null } : answer;
    }

    // Every VIP they have, with the servers it's on (VIPCore shares one between servers with the same ServerId)
    public async Task<List<(Vip Vip, List<string> Servers)>> OfAsync(PanelUser user) => (await KnownAsync(user)).Vips;

    // The same, and whether that's all of it: every connected server with VIPCore answered, and there is one (the bell, which
    // mustn't take a server that's away for news). limit: the page's, and the servers that are late are left out
    public async Task<(List<(Vip Vip, List<string> Servers)> Vips, bool Known)> KnownAsync(PanelUser user, Task? limit = null)
    {
        var asked = On ? _registry.All().Where(v => v.Online && user.CanUse(v.Name) && Offers(v)).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(v => (Server: v.Name, Answer: AskAsync(v, user.SteamId))).ToList() : new();
        var found = new List<(string Server, Vip Vip)>();
        bool known = asked.Count > 0;
        foreach (var (server, asking) in asked)   // All at once
        {
            Answer? answer = limit == null ? await asking : await asking.Within(limit);
            known &= answer is { Told: true };
            if (answer?.Vip is { } vip)
                found.Add((server, vip));
        }
        return (Tiles(found), known);
    }

    private static List<(Vip Vip, List<string> Servers)> Tiles(List<(string Server, Vip Vip)> found)
    {
        // One tile per tier and end day: each server's VIPCore keeps its own end time, seconds or minutes apart for one purchase.
        // The earliest end is shown, so it never says longer than any server gives
        return found.GroupBy(f => (Group: f.Vip.Group.ToLowerInvariant(), Day: f.Vip.Ends?.UtcDateTime.Date))
            .Select(g => (g.OrderBy(f => f.Vip.Ends).First().Vip, g.Select(f => f.Server).ToList())).ToList();
    }

    // How many have each group now (any case), for the VIP page's "Most picked": every row of VIPCore's list, read through one
    // server (VIPCore shares them between servers with the same ServerId), kept ten minutes. Only the counts leave here. Null:
    // it can't say (VIP off, no server with VIPCore, a refusal, or more than 8 pages)
    public async Task<Dictionary<string, int>?> CountsAsync()
    {
        if (!On)
            return null;
        if (_cache.TryGetValue(CountsKey, out Dictionary<string, int>? kept))
            return kept;
        return await _counting.Ask(CountsKey, async () =>
        {
            AgentConnection? connection = _registry.All().Where(Offers)
                .OrderBy(v => v.Connection?.Quiet == true || ServerNote.MayNotAnswer(v)).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                .Select(v => v.Connection).FirstOrDefault(c => c != null);
            Dictionary<string, int>? counts = connection == null ? null : await CountAsync(connection);
            _cache.Set(CountsKey, counts, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(counts == null ? 1 : 10) });
            return counts;
        });
    }

    private static async Task<Dictionary<string, int>?> CountAsync(AgentConnection connection)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int page = 1; page <= 8; page++)
        {
            CommandResult result = await connection.RunAsync("query", new() { ["source"] = Source, ["list"] = ListId, ["page"] = page.ToString(CultureInfo.InvariantCulture) }, "", "VIP status");
            if (!result.Ok || result.Data is not { } data)
                return null;
            foreach (var row in data.Rows)
                if (row.GetValueOrDefault("group") is { Length: > 0 } group)
                    counts[group] = counts.GetValueOrDefault(group) + 1;
            if (data.Rows.Count == 0 || page * Math.Max(1, data.PageSize) >= data.Total)
                return counts;
        }
        return null;
    }

    // After staff changed it
    public void Forget(string steamId)
    {
        foreach (ServerView view in _registry.All())
            _cache.Remove(Key(view.Name, steamId));
        _cache.Remove(CountsKey);
    }

    private const string CountsKey = "counts";

    private static string Key(string server, string steamId) => $"{server.ToLowerInvariant()}:{steamId}";
}
