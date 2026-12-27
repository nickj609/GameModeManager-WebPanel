using System.Security.Cryptography;
using System.Text;
using GmmPanel.Data;
using GmmPanel.Commands;
using GmmPanel.Pages;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Agents;

// What visitors and players may read: a fixed set of lists with fewer columns (no admin names), and a player's own rows.
// Read through a connected server that has the plugin (their databases are shared), and kept a minute, so visitors can't
// make the game servers busy. Each question goes to one of those servers, picked by the question (Order): the same one
// while they stay up, so a player's own rows come from one place, and spread over all of them, so no server's main thread
// answers every visitor and no server, whatever it's named, decides the public lists alone. Only when that one can't answer
// does the next in the question's order.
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
    // Mixed into Order, new each start: nobody can choose a server name that wins a given question
    private readonly byte[] _salt = RandomNumberGenerator.GetBytes(16);

    public PublicData(AgentRegistry registry)
    {
        _registry = registry;
    }

    // Whether any connected server can show this list now
    public bool Offers(string source, string list) => Servers(source, list).Any();

    public Task<CommandResult> PublicAsync(string source, string list, int page, string search, string filter) =>
        ReadAsync(source, list, Public, page, search, filter, own: null);

    // A player's ban in force, or null: none, or no server can say
    public async Task<Dictionary<string, string?>?> BanAsync(string steamId) => !Offers("simpleadmin", "bans") ? null
        : (await PublicAsync("simpleadmin", "bans", 1, steamId, "active")).Data?.Rows.FirstOrDefault(row => row.GetValueOrDefault("steamid") == steamId && Format.InForce(row));

    public Task<CommandResult> OwnAsync(string source, string list, string steamId) =>
        ReadAsync(source, list, Own, 1, steamId, "all", own: steamId);

    private async Task<CommandResult> ReadAsync(string source, string list, Dictionary<string, string[]> allowed, int page, string search, string filter, string? own)
    {
        if (!allowed.TryGetValue($"{source}/{list}", out string[]? columns))
            return new CommandResult(false, Lang.T("That list isn't public."));
        string question = $"{(own != null ? "own" : "public")}|{source}|{list}|{page}|{search}|{filter}";
        List<ServerView> servers = Order(Servers(source, list), question);
        if (servers.Count == 0)
            return new CommandResult(false, Lang.T("No connected server can show this right now."));
        if (_cache.TryGetValue(question, out CommandResult? cached) && cached != null)
            return cached;

        // Each server's own question: only lists with filters (bans: active or all) take one
        string? refused = null;
        var asks = new List<(AgentConnection Connection, Dictionary<string, string> Args)>();
        foreach (ServerView view in servers)
        {
            if (view.Connection is not { } connection || view.Status is not { } status || Offered(status, source, list) is not { } offered)
                continue;   // Gone or changed since
            var args = new Dictionary<string, string> { ["source"] = source, ["list"] = list, ["page"] = page.ToString() };
            if (search.Length > 0)
                args["search"] = search;
            if (filter.Length > 0 && offered.Filters.Contains(filter))
                args["filter"] = filter;
            if (CommandCatalog.Check("query", status, args) is { } problem)
                refused ??= problem;
            else
                asks.Add((connection, args));
        }
        if (asks.Count == 0)
            return new CommandResult(false, refused ?? Lang.T("No connected server can show this right now."));

        // The first page without a search is the same for everyone, so it always goes
        bool counted = own == null && (search.Length > 0 || page > 1);
        if (counted && !_registry.TakeShare())
            return new CommandResult(false, AgentConnection.TooMany);
        return await _asking.Ask(question, () => AskAsync(question, asks, counted, columns, own));
    }

    private async Task<CommandResult> AskAsync(string question, List<(AgentConnection Connection, Dictionary<string, string> Args)> asks, bool counted, string[] columns, string? own)
    {
        // Kept a minute for every visitor, so its own messages (a server that didn't answer) stay English: the page translates them
        CommandResult result = await Lang.English(() => Waiting.FirstAsync(asks.Select(ask => (Func<Task<CommandResult>>)(() =>
            ask.Connection.Quiet ? Task.FromResult(Waiting.Late)
            : counted && !_registry.TakeVisitor(ask.Connection) ? Task.FromResult(new CommandResult(false, AgentConnection.TooMany))
            : ask.Connection.RunAsync("query", ask.Args, "", "Public page"))))) ?? Waiting.Late;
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
        // Too many at once isn't kept: that's over when the minute is
        if (result.Message != AgentConnection.TooMany)
            _cache.Set(question, result, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(result.Ok ? 60 : 10) });
        return result;
    }

    // The connected servers that can show this list now
    private IEnumerable<ServerView> Servers(string source, string list) => _registry.All().Where(v => v.Online && Offered(v.Status, source, list) != null);

    private static DataList? Offered(StatusSnapshot? status, string source, string list) =>
        status?.Data?.FirstOrDefault(d => d.Id == source && d.Available)?.Lists.FirstOrDefault(l => l.Id == list);

    // The servers for a question, in the order they're asked: by their name, mixed with the question and the salt, highest
    // first (rendezvous hashing). Each question keeps its server while that server stays up, a server going away moves only its
    // own, and each has a next one of its own, so no server gets all of another's. The ones that may not answer come last
    internal List<ServerView> Order(IEnumerable<ServerView> servers, string question) => servers
        .Select(view => (View: view, Last: view.Connection?.Quiet == true || ServerNote.MayNotAnswer(view), Score: Score(view.Name, question)))
        .OrderBy(s => s.Last).ThenByDescending(s => s.Score).ThenBy(s => s.View.Name, StringComparer.OrdinalIgnoreCase)
        .Select(s => s.View).ToList();

    private ulong Score(string server, string question)
    {
        byte[] text = Encoding.UTF8.GetBytes($"{server.ToLowerInvariant()}\n{question}");
        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(_salt, text, hash);
        return BitConverter.ToUInt64(hash);
    }
}
