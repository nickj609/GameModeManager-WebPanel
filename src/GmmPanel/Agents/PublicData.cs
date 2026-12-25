using System.Security.Cryptography;
using System.Text;
using GmmPanel.Data;
using GmmPanel.Commands;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Agents;

// What visitors and players may read: a fixed set of lists with fewer columns (no admin names), and a player's own rows.
// Read through a connected server that has the plugin (their databases are shared), and kept a minute, so visitors can't
// make the game servers busy. Each question goes to one of those servers, picked by the question (Pick): the same one
// while they stay up, so a player's own rows come from one place, and spread over all of them, so no server's main thread
// answers every visitor and no server, whatever it's named, decides the public lists alone.
public sealed class PublicData
{
    // Public lists and the columns they show
    private static readonly Dictionary<string, string[]> Public = new()
    {
        ["simpleadmin/bans"] = new[] { "name", "steamid", "country", "reason", "created", "length", "status" },   // country: a code, from the ban's IP on the server
        ["simpleadmin/mutes"] = new[] { "name", "steamid", "country", "type", "reason", "created", "length", "status" }
    };

    // A signed-in player's own rows ("My profile"). A ban's origin (the server that issued it, GameModeManager 2.7.0+) isn't
    // shown: it sends their appeal to that server's staff
    private static readonly Dictionary<string, string[]> Own = new()
    {
        ["simpleadmin/bans"] = [.. Public["simpleadmin/bans"], "origin"],
        ["simpleadmin/mutes"] = Public["simpleadmin/mutes"],
        ["simpleadmin/warns"] = new[] { "reason", "created", "length", "status" }
    };

    private readonly AgentRegistry _registry;
    // Its own cache with a limit: visitors choose the search words, so it mustn't grow with them
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 1000 });
    private readonly Asking<CommandResult> _asking = new();
    // Mixed into Pick, new each start: nobody can choose a server name that wins a given question
    private readonly byte[] _salt = RandomNumberGenerator.GetBytes(16);

    public PublicData(AgentRegistry registry)
    {
        _registry = registry;
    }

    // Whether any connected server can show this list now
    public bool Offers(string source, string list) => Servers(source, list).Any();

    public Task<CommandResult> PublicAsync(string source, string list, int page, string search, string filter) =>
        ReadAsync(source, list, Public, page, search, filter, own: null);

    public Task<CommandResult> OwnAsync(string source, string list, string steamId) =>
        ReadAsync(source, list, Own, 1, steamId, "all", own: steamId);

    private async Task<CommandResult> ReadAsync(string source, string list, Dictionary<string, string[]> allowed, int page, string search, string filter, string? own)
    {
        if (!allowed.TryGetValue($"{source}/{list}", out string[]? columns))
            return new CommandResult(false, Lang.T("That list isn't public."));
        ServerView? view = Pick(Servers(source, list).ToList(), $"{(own != null ? "own" : "public")}|{source}|{list}|{page}|{search}|{filter}");
        if (view?.Status == null || view.Connection == null)
            return new CommandResult(false, Lang.T("No connected server can show this right now."));

        var args = new Dictionary<string, string> { ["source"] = source, ["list"] = list, ["page"] = page.ToString() };
        if (search.Length > 0)
            args["search"] = search;
        // Only lists with filters (bans: active or all) take one
        bool filters = view.Status.Data!.First(d => d.Id == source).Lists.First(l => l.Id == list).Filters.Contains(filter);
        if (filter.Length > 0 && filters)
            args["filter"] = filter;

        string key = $"{(own != null ? "own" : "public")}:{string.Join('|', args.OrderBy(a => a.Key).Select(a => a.Key + "=" + a.Value))}";
        if (_cache.TryGetValue(key, out CommandResult? cached) && cached != null)
            return cached;
        if (CommandCatalog.Check("query", view.Status, args) is string refused)
            return new CommandResult(false, refused);

        // The first page without a search is the same for everyone, so it always goes. A refusal isn't kept
        bool counted = own == null && (search.Length > 0 || page > 1);
        return await _asking.Ask(key, () => counted && !view.Connection.MayAskForVisitors() ? Task.FromResult(new CommandResult(false, AgentConnection.TooMany))
            : AskAsync(key, view.Connection, args, columns, own));
    }

    private async Task<CommandResult> AskAsync(string key, AgentConnection connection, Dictionary<string, string> args, string[] columns, string? own)
    {
        // Kept a minute for every visitor, so its own messages (a server that didn't answer) stay English: the page translates them
        CommandResult result = await Lang.English(() => connection.RunAsync("query", args, "", "Public page"));
        if (result.Ok && result.Data != null)
        {
            DataPage data = result.Data;
            var rows = own == null ? data.Rows : data.Rows.Where(row => row.GetValueOrDefault("steamid") == own).ToList();
            result = result with
            {
                Data = new DataPage
                {
                    Columns = data.Columns.Where(c => columns.Contains(c.Key)).ToList(),
                    Rows = rows.Select(row => row.Where(cell => columns.Contains(cell.Key)).ToDictionary(cell => cell.Key, cell => cell.Value)).ToList(),
                    Page = data.Page,
                    PageSize = data.PageSize,
                    Total = own == null ? data.Total : rows.Count
                }
            };
        }
        _cache.Set(key, result, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(result.Ok ? 60 : 10) });
        return result;
    }

    // The connected servers that can show this list now
    private IEnumerable<ServerView> Servers(string source, string list) => _registry.All()
        .Where(v => v.Online && v.Status?.Data?.Any(d => d.Id == source && d.Available && d.Lists.Any(l => l.Id == list)) == true);

    // The server for a question: the one whose name, mixed with the question and the salt, hashes highest (rendezvous
    // hashing). Each question keeps its server while that server stays up, and a server going away moves only its own
    internal ServerView? Pick(IReadOnlyList<ServerView> servers, string question)
    {
        ServerView? best = null;
        ulong top = 0;
        foreach (ServerView view in servers)
        {
            ulong score = Score(view.Name, question);
            if (best == null || score > top || score == top && string.Compare(view.Name, best.Name, StringComparison.OrdinalIgnoreCase) < 0)
                (best, top) = (view, score);
        }
        return best;
    }

    private ulong Score(string server, string question)
    {
        byte[] text = Encoding.UTF8.GetBytes($"{server.ToLowerInvariant()}\n{question}");
        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(_salt, text, hash);
        return BitConverter.ToUInt64(hash);
    }
}
