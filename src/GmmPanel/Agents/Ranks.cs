using System.Globalization;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Agents;

// K4-System's ranks and missions, as the servers' GameModeManager reads them: the Ranks board on Stats, and a player's own
// rank, points and missions on their profile. Nothing is written. The site's ranks are the ones most servers share (the same
// K4 database and table prefix): profiles, the Missions page and the hall of fame read those. A server with ranks of its own
// isn't on them (its Plugins row says so), but Stats can pick its set instead (Picks). Off until the owner turns Ranks &
// missions on.
public sealed class Ranks
{
    public const string Source = "k4system";

    private readonly AgentRegistry _registry;
    private readonly PanelStore _store;
    private readonly UserPrefs _prefs;
    // Visitors choose the search words, so it has a limit
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 5000 });
    private readonly Asking<CommandResult> _asking = new();

    public Ranks(AgentRegistry registry, PanelStore store, UserPrefs prefs)
    {
        _registry = registry;
        _store = store;
        _prefs = prefs;
    }

    public sealed record Standing(string Place, string Rank, string? Number, string Points, string? Next, string? ToGo, string Streak, bool HasMissions, string Name = "");   // Name: the one K4 last saw
    public sealed record Mission(string Difficulty, string Text, int Progress, int Target, int Reward, bool Done, DateTimeOffset? Ends, DateOnly? Day, string? Icon, bool Finished,
        int? Credits = null, bool Listed = false)   // Listed: one of all the missions there are, nobody's (the Missions page)
    {
        public bool Weekly => Difficulty == "weekly";
        public string Level => Difficulty switch { "easy" => Lang.T("Easy"), "medium" => Lang.T("Medium"), "hard" => Lang.T("Hard"), _ => Lang.T("Weekly") };
    }

    public bool On => Features.On(_store.Current, "ranks");

    // The sets of servers with K4 data of their own: servers that share its database and table prefix are one set, each in
    // name order. The site's ranks (the set with the most servers) first. Offline ones count too, by what they last sent, so
    // the board doesn't change to another server's ranks while they restart
    public List<List<string>> Groups() => _registry.All().Select(v => (v.Name, Data: Find(v))).Where(v => v.Data is { Available: true })
        .GroupBy(v => v.Data!.Database ?? v.Name, v => v.Name)
        .Select(g => g.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList())
        .OrderByDescending(g => g.Count).ThenBy(g => g[0], StringComparer.OrdinalIgnoreCase).ToList();

    // The servers that share the site's ranks, or the set a server is in (Stats' server picker); one in no set: the site's
    private List<string> Servers(string? pick = null)
    {
        List<List<string>> groups = Groups();
        return (pick is { Length: > 0 } ? groups.FirstOrDefault(g => g.Contains(pick, StringComparer.OrdinalIgnoreCase)) : null) ?? groups.FirstOrDefault() ?? new();
    }

    // Stats' server picker for a board: each set that can show it now, by its first server, the site's first. Empty while
    // only one can, so servers that share one database show once and a site with one set has no picker
    public List<(string Key, List<string> Servers)> Picks(string list)
    {
        if (!On)
            return new();
        var picks = Groups().Where(g => Offers(list, g)).Select(g => (g[0], g)).ToList();
        return picks.Count > 1 ? picks : new();
    }

    // Whether a connected server can show the ranks, and the Missions board
    public bool Ready => On && Offers("ranks");
    public bool HasTop => On && Offers("top");
    public bool HasPool => On && Offers("pool");

    // The K/D and HS% boards (GameModeManager 2.7.0 or newer): without them the Kills board still shows both rates
    public bool HasRates => On && Offers("kdboard") && Offers("hsboard");

    // The kills those boards need before they rank a player (Site settings, Features)
    public int Minimum => _store.Current.Stats.Minimum;

    // For K4-System's row on a server's Plugins: null when the server sends nothing about it. Apart: it has ranks of its own
    public (bool Ready, string? Reason, bool Apart)? State(string server)
    {
        if (Find(_registry.Find(server)) is not { } own)
            return null;
        return (own.Available, own.Reason, own.Available && !Servers().Contains(server));
    }

    // A board of everyone: "ranks" by points, "top" by missions finished, "statboard" by kills, "kdboard" and "hsboard" by
    // their rate (of those with Minimum kills); the site's, or the set of a server picked on Stats. Players who hide their
    // profile are left off, and the places counted without them, as on the panel's own boards: a place missing from the list
    // would say that someone's hidden there
    public async Task<CommandResult> BoardAsync(string list, string search, int page, string? pick = null)
    {
        int? min = list is "kdboard" or "hsboard" ? Minimum : null;
        bool whole = search.Length == 0;
        var asked = ReadAsync(list, search, page, pick: pick, min: min);
        var top = (whole && page == 1) || !_prefs.AnyHidden ? asked : ReadAsync(list, "", 1, pick: pick, min: min);
        CommandResult result = await asked;
        if (result.Data is not { Rows.Count: > 0 } data || !_prefs.AnyHidden)
            return result;
        var hidden = Hidden((await top.Within(Task.Delay(TopWait)))?.Data, data);
        if (hidden.Count == 0)
            return result;
        // The rows are copies: the answer is kept for everyone
        return result with
        {
            Data = new DataPage
            {
                Columns = data.Columns, Page = data.Page, PageSize = data.PageSize, Total = data.Total, LeftOff = whole ? hidden.Count : data.Rows.Count(IsHidden),
                Rows = data.Rows.Where(r => !IsHidden(r)).Select(r => r.ContainsKey("place") ? new Dictionary<string, string?>(r) { ["place"] = Without(hidden, r["place"]) } : r).ToList()
            }
        };
    }

    // How long a place waits for the board's first page once its own answer is in. Without it, the place stays K4's
    private static readonly TimeSpan TopWait = TimeSpan.FromSeconds(1);

    private bool IsHidden(Dictionary<string, string?> row) => _prefs.IsHidden(row.GetValueOrDefault("steamid") ?? "");

    // The places of a board's hidden players: those on its first page and on the page shown. Others further down aren't known, so
    // there K4's numbers can still skip one
    private List<int> Hidden(params DataPage?[] pages) => pages.OfType<DataPage>().SelectMany(p => p.Rows).Where(IsHidden)
        .DistinctBy(r => r.GetValueOrDefault("steamid")).Select(r => PlaceOf(r.GetValueOrDefault("place"))).ToList();

    // A place counted without the hidden players above it (K4's: one more than everyone with a better score)
    private static string? Without(List<int> hidden, string? place) => PlaceOf(place) is > 0 and var at && hidden.Count(p => p > 0 && p < at) is > 0 and var above
        ? (at - above).ToString("N0", CultureInfo.InvariantCulture) : place;

    private static int PlaceOf(string? place) => int.TryParse(place, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int at) ? at : 0;

    // Where a player stands, or null when they have no rank yet
    public async Task<Standing?> OfAsync(string steamId) => (await KnownAsync(steamId)).Standing;

    // The same, and whether a server answered: without one, having no rank says nothing
    public async Task<(Standing? Standing, bool Known)> KnownAsync(string steamId)
    {
        var rows = await RowsAsync("player", steamId);
        // Their place as the board counts it
        var hidden = rows is { Count: > 0 } && _prefs.AnyHidden && Offers("ranks") ? Hidden((await ReadAsync("ranks", "", 1).Within(Task.Delay(TopWait)))?.Data) : new();
        return (rows is not [var row, ..] ? null
            : new Standing(Without(hidden, row.GetValueOrDefault("place")) ?? "", row.GetValueOrDefault("rank") ?? "", row.GetValueOrDefault("rank.no"), row.GetValueOrDefault("points") ?? "0",
                row.GetValueOrDefault("next"), row.GetValueOrDefault("togo"), row.GetValueOrDefault("streak") ?? "0", Offers("missions"), row.GetValueOrDefault("name") ?? ""),
            rows != null);
    }

    // The lists below are null when no server answered, and empty when there's nothing in them

    // Today's missions and the week's, or the ones finished in the last two weeks (newest first), worded in the reader's
    // language by K4's own translations
    public Task<List<Mission>?> MissionsAsync(string steamId) => MissionsAsync("missions", steamId);
    // Those that begin again each day, without the week's: what every count of them is about (the account menu, the Servers page).
    // Counted too, the week's would keep a finished day at 3 / 4, and once it's done begin the next one at 1 / 4
    public async Task<List<Mission>?> TodayAsync(string steamId) => (await MissionsAsync(steamId))?.Where(m => !m.Weekly).ToList();
    public Task<List<Mission>?> CompletedAsync(string steamId) => MissionsAsync("completed", steamId);

    private async Task<List<Mission>?> MissionsAsync(string list, string steamId) =>
        (await RowsAsync(list, steamId, Lang.Current))?.Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("mission"))).Select(row => new Mission(
            row.GetValueOrDefault("difficulty") ?? "", row["mission"]!, Number(row, "progress"), Math.Max(1, Number(row, "target")), Number(row, "reward"), row.GetValueOrDefault("done") == "yes",
            UnixTime.Read(row.GetValueOrDefault("ends.at")),
            DateOnly.TryParseExact(row.GetValueOrDefault("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null,
            row.GetValueOrDefault("icon"), Finished: list == "completed")).ToList();

    // Every mission K4 can hand out, easiest first, in the reader's language (GameModeManager 2.5.0 or newer). Credits: what
    // the store also pays, when it does
    public async Task<List<Mission>?> PoolAsync()
    {
        var missions = new List<Mission>();
        if (!On || !Offers("pool"))
            return missions;
        for (int page = 1; page <= 4; page++)
        {
            if ((await ReadAsync("pool", "", page, Lang.Current)).Data is not { } data)
                return page == 1 ? null : missions;
            missions.AddRange(data.Rows.Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("mission"))).Select(row => new Mission(
                row.GetValueOrDefault("difficulty") ?? "", row["mission"]!, 0, Math.Max(1, Number(row, "target")), Number(row, "reward"), false,
                UnixTime.Read(row.GetValueOrDefault("ends.at")),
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

    // The kills board with K/D and headshot share worked out, in place of deaths, assists and headshots; a K/D past clear
    // bounds is marked good or bad for its colour ("kd.tone"). A headshot share stays plain: a high one isn't "good" as a
    // high K/D is. Other boards are left as they are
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
                ["kills"] = Data.Lang.Num(Count("kills")),
                ["mvp"] = Data.Lang.Num(Count("mvp")),
                ["kd"] = stats.Kd?.ToString("0.00", Data.Lang.Numbers), ["kd.tone"] = Stats.KdClass(stats.Kd),
                ["hs"] = stats.Hs is { } hs ? Data.Lang.Percent(hs) : null
            };
            return copy;
        }).ToList();
        return result with { Data = new DataPage { Columns = columns, Rows = rows, Page = data.Page, PageSize = data.PageSize, Total = data.Total, LeftOff = data.LeftOff } };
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
    public async Task<List<Achievement>?> AllAchievementsAsync()
    {
        var all = new List<Achievement>();
        if (!On || !Offers("allachievements"))
            return all;
        for (int page = 1; page <= 4; page++)
        {
            if ((await ReadAsync("allachievements", "", page, Lang.Current)).Data is not { } data)
                return page == 1 ? null : all;
            all.AddRange(data.Rows.Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("name"))).Select(row => Achieve(row, false)));
            if (data.Rows.Count == 0 || page * data.PageSize >= data.Total)
                break;
        }
        return all;
    }

    // One player's: every achievement with how far they are
    public async Task<List<Achievement>?> AchievementsAsync(string steamId) =>
        (await RowsAsync("achievements", steamId, Lang.Current))?.Where(row => !string.IsNullOrEmpty(row.GetValueOrDefault("name"))).Select(row => Achieve(row, true)).ToList();

    private static Achievement Achieve(Dictionary<string, string?> row, bool own) => new(row["name"]!, row.GetValueOrDefault("goal") ?? "", Math.Max(1, Number(row, "target")),
        Number(row, "points"), row.GetValueOrDefault("icon"), Number(row, "players"),
        own && row.GetValueOrDefault("progress") is { Length: > 0 } ? Number(row, "progress") : null,
        own && DateTime.TryParseExact(row.GetValueOrDefault("unlocked"), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime at)
            ? new DateTimeOffset(at, TimeSpan.Zero) : null);

    private static int Number(Dictionary<string, string?> row, string key) => int.TryParse(row.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0;

    private static DataSource? Find(ServerView? view) => view?.Status?.Data?.FirstOrDefault(d => d.Id == Source);

    private bool Offers(string list) => Offers(list, Servers());

    private bool Offers(string list, List<string> servers) => servers.Any(s => _registry.Find(s) is { Online: true } view && Find(view)?.Lists.Any(l => l.Id == list) == true);

    // One player's rows: theirs only, whatever the server answered. Every page the server has, up to four (two weeks of
    // missions are at most 45). Null when no server answered
    private async Task<List<Dictionary<string, string?>>?> RowsAsync(string list, string steamId, string filter = "")
    {
        var rows = new List<Dictionary<string, string?>>();
        if (!On || !Offers(list))
            return rows;
        for (int page = 1; page <= 4; page++)
        {
            if ((await ReadAsync(list, steamId, page, filter)).Data is not { } data)
                return page == 1 ? null : rows;
            rows.AddRange(data.Rows.Where(r => r.GetValueOrDefault("steamid") == steamId));
            if (data.Rows.Count == 0 || page * data.PageSize >= data.Total)
                break;
        }
        return rows;
    }

    // From the first server of the set that answers, kept a minute. min: the kills the K/D and HS% boards need
    private async Task<CommandResult> ReadAsync(string list, string search, int page, string filter = "", string? pick = null, int? min = null)
    {
        List<string> servers = Servers(pick);
        string key = $"{list}|{filter}|{page}|{search}|{servers.FirstOrDefault()}|{min}";
        if (_cache.TryGetValue(key, out CommandResult? kept) && kept != null)
            return kept;
        // The first page without a search is the same for everyone, so it always goes
        bool counted = search.Length > 0 || page > 1;
        if (counted && !_registry.TakeShare())
            return new CommandResult(false, AgentConnection.TooMany);
        return await _asking.Ask(key, () => AskAsync(key, servers, counted, list, search, page, filter, min));
    }

    private async Task<CommandResult> AskAsync(string key, List<string> servers, bool counted, string list, string search, int page, string filter, int? min)
    {
        // In name order, the ones that may not answer last
        var views = servers.Select(server => _registry.Find(server)).OfType<ServerView>().OrderBy(ServerNote.MayNotAnswer);
        var asks = new List<Func<Task<CommandResult>>>();
        foreach (ServerView view in views)
        {
            if (view.Connection is not { } connection || Find(view)?.Lists.FirstOrDefault(l => l.Id == list) is not { } offered)
                continue;
            var args = new Dictionary<string, string> { ["source"] = Source, ["list"] = list, ["page"] = page.ToString(CultureInfo.InvariantCulture) };
            if (search.Length > 0)
                args["search"] = search;
            if (offered.Filters.Contains(filter))
                args["filter"] = filter;
            if (min is int kills)
                args["min"] = kills.ToString(CultureInfo.InvariantCulture);
            asks.Add(() => connection.Quiet ? Task.FromResult(Waiting.Late)
                : counted && !_registry.TakeVisitor(connection) ? Task.FromResult(new CommandResult(false, AgentConnection.TooMany))
                : connection.RunAsync("query", args, "", "Ranks"));
        }
        // Kept for everyone, so its own messages stay English: the page translates them
        CommandResult result = await Lang.English(() => Waiting.FirstAsync(asks)) ?? new CommandResult(false, "No connected server can show this right now.");
        // Too many at once isn't kept: that's over when the minute is
        if (result.Message != AgentConnection.TooMany)
            _cache.Set(key, result, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(result.Ok ? 60 : 10) });
        return result;
    }
}
