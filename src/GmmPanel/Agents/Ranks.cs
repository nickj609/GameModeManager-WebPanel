using System.Globalization;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Agents;

// K4-System's ranks and missions, as the servers' GameModeManager reads them: the Ranks board on Stats, and a player's own
// rank, points and missions on their profile. Nothing is written. There's one board for the whole site: the ranks most servers
// share (the same K4 database and table prefix). A server with ranks of its own isn't on it; its Plugins row says so. Off until
// the owner turns Ranks & missions on.
public sealed class Ranks
{
    public const string Source = "k4system";

    private readonly AgentRegistry _registry;
    private readonly PanelStore _store;
    // Visitors choose the search words, so it has a limit
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 5000 });

    public Ranks(AgentRegistry registry, PanelStore store)
    {
        _registry = registry;
        _store = store;
    }

    public sealed record Standing(string Place, string Rank, string? Number, string Points, string? Next, string? ToGo, string Streak, bool HasMissions);
    public sealed record Mission(string Difficulty, string Text, int Progress, int Target, int Reward, bool Done, DateTimeOffset? Ends, DateOnly? Day, string? Icon, bool Finished,
        int? Credits = null, bool Listed = false)   // Listed: one of all the missions there are, nobody's (the Missions page)
    {
        public bool Weekly => Difficulty == "weekly";
        public string Level => Difficulty switch { "easy" => Lang.T("Easy"), "medium" => Lang.T("Medium"), "hard" => Lang.T("Hard"), _ => Lang.T("Weekly") };
    }

    public bool On => Features.On(_store.Current, "ranks");

    // The servers that share the site's ranks. Offline ones count too, by what they last sent, so the board doesn't change to
    // another server's ranks while they restart
    private List<string> Servers() => _registry.All().Select(v => (v.Name, Data: Find(v))).Where(v => v.Data is { Available: true })
        .GroupBy(v => v.Data!.Database ?? v.Name, v => v.Name)
        .Select(g => g.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList())
        .OrderByDescending(g => g.Count).ThenBy(g => g[0], StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? new();

    // Whether a connected server can show the ranks, and the Missions board
    public bool Ready => On && Offers("ranks");
    public bool HasTop => On && Offers("top");
    public bool HasPool => On && Offers("pool");

    // For K4-System's row on a server's Plugins: null when the server sends nothing about it. Apart: it has ranks of its own
    public (bool Ready, string? Reason, bool Apart)? State(string server)
    {
        if (Find(_registry.Find(server)) is not { } own)
            return null;
        return (own.Available, own.Reason, own.Available && !Servers().Contains(server));
    }

    // A board of everyone: "ranks" by points, or "top" by missions finished
    public Task<CommandResult> BoardAsync(string list, string search, int page) => ReadAsync(list, search, page);

    // Where a player stands, or null when they have no rank yet
    public async Task<Standing?> OfAsync(string steamId) => await RowsAsync("player", steamId) is not [var row, ..] ? null
        : new Standing(row.GetValueOrDefault("place") ?? "", row.GetValueOrDefault("rank") ?? "", row.GetValueOrDefault("rank.no"), row.GetValueOrDefault("points") ?? "0",
            row.GetValueOrDefault("next"), row.GetValueOrDefault("togo"), row.GetValueOrDefault("streak") ?? "0", Offers("missions"));

    // Today's missions and the week's, or the ones finished in the last two weeks (newest first), worded in the reader's
    // language by K4's own translations
    public Task<List<Mission>> MissionsAsync(string steamId) => MissionsAsync("missions", steamId);
    public Task<List<Mission>> CompletedAsync(string steamId) => MissionsAsync("completed", steamId);

    private async Task<List<Mission>> MissionsAsync(string list, string steamId) =>
        (await RowsAsync(list, steamId, Lang.Current)).Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("mission"))).Select(row => new Mission(
            row.GetValueOrDefault("difficulty") ?? "", row["mission"]!, Number(row, "progress"), Math.Max(1, Number(row, "target")), Number(row, "reward"), row.GetValueOrDefault("done") == "yes",
            long.TryParse(row.GetValueOrDefault("ends.at"), NumberStyles.None, CultureInfo.InvariantCulture, out long ends) ? DateTimeOffset.FromUnixTimeSeconds(ends) : null,
            DateOnly.TryParseExact(row.GetValueOrDefault("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null,
            row.GetValueOrDefault("icon"), Finished: list == "completed")).ToList();

    // Every mission K4 can hand out, easiest first, in the reader's language (GameModeManager 2.5.0 or newer). Credits: what
    // the store also pays, when it does
    public async Task<List<Mission>> PoolAsync()
    {
        var missions = new List<Mission>();
        if (!On || !Offers("pool"))
            return missions;
        for (int page = 1; page <= 4; page++)
        {
            if ((await ReadAsync("pool", "", page, Lang.Current)).Data is not { } data)
                break;
            missions.AddRange(data.Rows.Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("mission"))).Select(row => new Mission(
                row.GetValueOrDefault("difficulty") ?? "", row["mission"]!, 0, Math.Max(1, Number(row, "target")), Number(row, "reward"), false,
                long.TryParse(row.GetValueOrDefault("ends.at"), NumberStyles.None, CultureInfo.InvariantCulture, out long ends) ? DateTimeOffset.FromUnixTimeSeconds(ends) : null,
                null, row.GetValueOrDefault("icon"), false, row.GetValueOrDefault("credits") is { Length: > 0 } ? Number(row, "credits") : null, Listed: true)));
            if (data.Rows.Count == 0 || page * data.PageSize >= data.Total)
                break;
        }
        return missions;
    }

    private static int Number(Dictionary<string, string?> row, string key) => int.TryParse(row.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0;

    private static DataSource? Find(ServerView? view) => view?.Status?.Data?.FirstOrDefault(d => d.Id == Source);

    private bool Offers(string list) => Servers().Any(s => _registry.Find(s) is { Online: true } view && Find(view)?.Lists.Any(l => l.Id == list) == true);

    // One player's rows: theirs only, whatever the server answered. Every page the server has, up to four (two weeks of
    // missions are at most 45)
    private async Task<List<Dictionary<string, string?>>> RowsAsync(string list, string steamId, string filter = "")
    {
        var rows = new List<Dictionary<string, string?>>();
        if (!On || !Offers(list))
            return rows;
        for (int page = 1; page <= 4; page++)
        {
            if ((await ReadAsync(list, steamId, page, filter)).Data is not { } data)
                break;
            rows.AddRange(data.Rows.Where(r => r.GetValueOrDefault("steamid") == steamId));
            if (data.Rows.Count == 0 || page * data.PageSize >= data.Total)
                break;
        }
        return rows;
    }

    // From the first server that answers, kept a minute
    private async Task<CommandResult> ReadAsync(string list, string search, int page, string filter = "")
    {
        string key = $"{list}|{filter}|{page}|{search}";
        if (_cache.TryGetValue(key, out CommandResult? kept) && kept != null)
            return kept;
        var result = new CommandResult(false, "No connected server can show this right now.");
        foreach (string server in Servers())
        {
            if (_registry.Find(server) is not { Connection: { } connection } view || Find(view)?.Lists.FirstOrDefault(l => l.Id == list) is not { } offered)
                continue;
            var args = new Dictionary<string, string> { ["source"] = Source, ["list"] = list, ["page"] = page.ToString(CultureInfo.InvariantCulture) };
            if (search.Length > 0)
                args["search"] = search;
            if (offered.Filters.Contains(filter))
                args["filter"] = filter;
            result = await connection.RunAsync("query", args, "", "Ranks");
            if (result.Ok)
                break;
        }
        _cache.Set(key, result, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(result.Ok ? 60 : 10) });
        return result;
    }
}
