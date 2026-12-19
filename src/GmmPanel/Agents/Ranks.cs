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

    // A player's K4 stats (GameModeManager 2.6.0 or newer, while K4's stats module is on), with the rates worked out here.
    // Rates are null when there's too little to go on
    public sealed record Stats(long Kills, long Deaths, long Assists, long Headshots, long Mvps, long RoundsWon, long RoundsLost, long Played)
    {
        public double? Kd => Kills + Deaths < 20 ? null : (double)Kills / Math.Max(1, Deaths);
        public double? Hs => Kills < 20 ? null : 100.0 * Headshots / Kills;
        public double? Wins => RoundsWon + RoundsLost < 20 ? null : 100.0 * RoundsWon / (RoundsWon + RoundsLost);

        // Good, bad or neither, for the colour: around 1 K/D and half the rounds is the middle; a headshot share like most players'
        public static string? KdClass(double? kd) => kd switch { null => null, >= 1.2 => "stat-good", < 0.8 => "stat-bad", _ => null };
        public static string? HsClass(double? hs) => hs switch { null => null, >= 50 => "stat-good", < 25 => "stat-bad", _ => null };
        public static string? WinClass(double? wins) => wins switch { null => null, >= 55 => "stat-good", < 45 => "stat-bad", _ => null };
    }

    public bool HasStats => On && Offers("stats");

    // The kills board with K/D and headshot share worked out, each marked good or bad for its colour ("kd.tone"), in place of
    // deaths, assists and headshots. Other boards are left as they are
    public static CommandResult WithRates(CommandResult result)
    {
        if (result.Data is not { } data || !data.Columns.Any(c => c.Key == "deaths"))
            return result;
        var columns = data.Columns.Where(c => c.Key is not ("deaths" or "assists" or "headshots")).ToList();
        int at = columns.FindIndex(c => c.Key == "kills") + 1;
        columns.InsertRange(at, new[] { new DataColumn { Key = "kd", Label = "K/D", Kind = "number" }, new DataColumn { Key = "hs", Label = "HS%", Kind = "number" } });
        var rows = data.Rows.Select(row =>
        {
            long Count(string key) => long.TryParse(row.GetValueOrDefault(key), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out long n) ? n : 0;
            var stats = new Stats(Count("kills"), Count("deaths"), 0, Count("headshots"), 0, 0, 0, 0);
            var copy = new Dictionary<string, string?>(row)
            {
                ["kills"] = Count("kills").ToString("N0", CultureInfo.CurrentCulture),
                ["mvp"] = Count("mvp").ToString("N0", CultureInfo.CurrentCulture),
                ["kd"] = stats.Kd?.ToString("0.00", CultureInfo.CurrentCulture), ["kd.tone"] = Stats.KdClass(stats.Kd),
                ["hs"] = stats.Hs is { } hs ? hs.ToString("0", CultureInfo.CurrentCulture) + "%" : null, ["hs.tone"] = Stats.HsClass(stats.Hs)
            };
            return copy;
        }).ToList();
        return result with { Data = new DataPage { Columns = columns, Rows = rows, Page = data.Page, PageSize = data.PageSize, Total = data.Total } };
    }
    public bool HasAchievements => On && Offers("allachievements");

    public async Task<Stats?> StatsAsync(string steamId)
    {
        if (await RowsAsync("stats", steamId) is not [var row, ..])
            return null;
        long Count(string key) => long.TryParse(row.GetValueOrDefault(key), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out long n) ? n : 0;
        return new Stats(Count("kills"), Count("deaths"), Count("assists"), Count("headshots"), Count("mvp"), Count("round_win"), Count("round_lose"), Count("played"));
    }

    // An achievement: everyone's (Players: how many have it) or one player's (Progress, and Unlocked once they have it)
    public sealed record Achievement(string Name, string Goal, int Target, int Points, string? Icon, int Players, int? Progress, DateTimeOffset? Unlocked)
    {
        public bool Done => Unlocked != null;
    }

    // Every achievement, in K4's order, in the reader's language
    public async Task<List<Achievement>> AllAchievementsAsync()
    {
        var all = new List<Achievement>();
        if (!On || !Offers("allachievements"))
            return all;
        for (int page = 1; page <= 4; page++)
        {
            if ((await ReadAsync("allachievements", "", page, Lang.Current)).Data is not { } data)
                break;
            all.AddRange(data.Rows.Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("name"))).Select(row => Achieve(row, false)));
            if (data.Rows.Count == 0 || page * data.PageSize >= data.Total)
                break;
        }
        return all;
    }

    // One player's: every achievement with how far they are
    public async Task<List<Achievement>> AchievementsAsync(string steamId) =>
        (await RowsAsync("achievements", steamId, Lang.Current)).Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("name"))).Select(row => Achieve(row, true)).ToList();

    private static Achievement Achieve(Dictionary<string, string?> row, bool own) => new(row["name"]!, row.GetValueOrDefault("goal") ?? "", Math.Max(1, Number(row, "target")),
        Number(row, "points"), row.GetValueOrDefault("icon"), Number(row, "players"),
        own && row.GetValueOrDefault("progress") is { Length: > 0 } ? Number(row, "progress") : null,
        own && DateTime.TryParseExact(row.GetValueOrDefault("unlocked"), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime at)
            ? new DateTimeOffset(at, TimeSpan.Zero) : null);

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
