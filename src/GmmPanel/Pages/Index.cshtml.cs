using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Pages;

// The main page: every server as a server browser like Steam's or BattleMetrics', sortable by any column (busiest first), with
// a search, a mode filter and "With players", 25 a page. Staff get a button to what they may do on each.
[EnableRateLimiting("public")]
public class IndexModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly History _history;
    private readonly MapPictures _maps;
    private readonly SteamProfile _steam;
    private readonly UserPrefs _prefs;
    private readonly Backgrounds _backgrounds;
    private readonly IMemoryCache _cache;
    private readonly Ranks _ranks;
    private readonly Stores _stores;

    public IndexModel(PanelStore store, AgentRegistry registry, History history, MapPictures maps, SteamProfile steam, UserPrefs prefs, Backgrounds backgrounds, IMemoryCache cache,
        Ranks ranks, Stores stores)
    {
        _stores = stores;
        _ranks = ranks;
        _cache = cache;
        _backgrounds = backgrounds;
        _prefs = prefs;
        _steam = steam;
        _maps = maps;
        _history = history;
        _store = store;
        _registry = registry;
    }

    public List<ServerView> Servers { get; private set; } = new();

    public const int PageSize = 25;
    [BindProperty(SupportsGet = true)] public string Q { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string Mode { get; set; } = "";
    [BindProperty(SupportsGet = true)] public bool On { get; set; }
    [BindProperty(SupportsGet = true)] public string Sort { get; set; } = "";   // "key" or "-key"; "" busiest first
    [BindProperty(SupportsGet = true)] public int P { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public string Region { get; set; } = "";   // A place's id (ServerPlaces), "" any
    [BindProperty(SupportsGet = true)] public string Tag { get; set; } = "";      // One of the owner's tags, "" any

    // Where the servers are (Site settings, Servers): the filter shows with servers in two or more places
    public List<ServerPlaces.Place> Places { get; private set; } = new();
    public bool Regions => ServerPlaces.Filters(All, Places.Count);
    // Six or more servers: their current modes as tabs over the list
    public bool ModeTabs => ServerPlaces.ModeTabs(All, Modes.Count);
    // Each server's entry (its location and tags), by its ID
    public ServerEntry? Entry(ServerView view) => _store.Current.Servers.FirstOrDefault(s => s.Name == view.Name);

    public List<ServerView> Rows { get; private set; } = new();
    public int Total { get; private set; }
    public int All => Servers.Count;
    public int Pages => Math.Max(1, (Total + PageSize - 1) / PageSize);
    public List<string> Modes { get; private set; } = new();
    // Staff: the button beside Connect, Manage or else Moderate. Both pages make that server the one staff pages work on
    public Dictionary<string, (string Url, string Label)> StaffLinks { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Number(ServerView view) => _store.Current.Servers.FindIndex(s => s.Name == view.Name);   // For ids: a name can hold spaces

    public string PageUrl(int page, string? sort = null, string? mode = null, string? region = null, string? tag = null) =>
        $"/?q={Uri.EscapeDataString(Q)}&mode={Uri.EscapeDataString(mode ?? Mode)}{(On ? "&on=true" : "")}&p={page}" +
        ((sort ?? Sort) is { Length: > 0 } order ? $"&sort={Uri.EscapeDataString(order)}" : "") +
        ((region ?? Region) is { Length: > 0 } place ? $"&region={Uri.EscapeDataString(place)}" : "") +
        ((tag ?? Tag) is { Length: > 0 } chip ? $"&tag={Uri.EscapeDataString(chip)}" : "");
    public Dictionary<string, Access> Rights { get; } = new(StringComparer.OrdinalIgnoreCase);

    // The lines above the cards: one for everyone, one about the person signed in, one with what staff should look at.
    // Each shows only when it has something to say.
    public int Online { get; private set; }
    public int Week { get; private set; }
    public string? BusyHours { get; private set; }
    public string? Busiest { get; private set; }
    public History.PlayerRecord? Me { get; private set; }
    public long MyPlayed { get; private set; }
    public string? MyServer { get; private set; }
    public string? MyAvatar => Viewer == null ? null : _steam.KnownAvatar(Viewer.SteamId);
    // The signed-in card, as a player hub: their K4 rank and the way to the next one, today's missions and their store
    // credits, each while its feature is on and a server can tell
    public Ranks.Standing? MyRank { get; private set; }
    public List<Ranks.Mission>? MyToday { get; private set; }   // Today's, not the week's; null: no missions to show
    public long? MyCredits { get; private set; }
    public string Href(string page) => SitePages.Href(_store.Current, page);   // Where the owner put a page (Site settings, Pages)

    // The owner's Discord link (a community link with the Discord icon), as a line at the end for everyone
    public string? Discord => _store.Current.Links.FirstOrDefault(l => l.Icon == "discord" && !l.NoCard)?.Url;   // Its Join line, unless switched off

    public async Task OnGetAsync()
    {
        await LoadAsync();
        List();
        Task hub = HubAsync();   // Asked for while the rest loads
        Task carousel = CarouselAsync();
        await LinesAsync();
        await CommunityAsync();
        await hub;
        await carousel;
        ListModes();
    }

    private async Task HubAsync()
    {
        if (Viewer is not { } me)
            return;
        Task limit = Task.Delay(Waiting.Extras);   // The card goes without what a server is late with
        Task<long?> credits = FeatureOn("store") ? CreditsAsync(me) : Task.FromResult<long?>(null);
        if (_ranks.Ready && await _ranks.OfAsync(me.SteamId).Within(limit) is { } rank)
        {
            MyRank = rank;
            if (rank.HasMissions)
                MyToday = (await _ranks.MissionsAsync(me.SteamId).Within(limit))?.Where(m => !m.Weekly).ToList();
        }
        MyCredits = await credits.Within(limit);
    }

    // Their credits in the store of the server they're on, else the first (as the Store page opens), kept half a minute
    private async Task<long?> CreditsAsync(PanelUser me)
    {
        string key = "home:credits:" + me.SteamId;
        if (_cache.TryGetValue(key, out long kept))
            return kept;
        if (_stores.Servers(me) is not [var server, ..])
            return null;
        var result = await _stores.ReadAsync(me, server);
        if (!result.Ok || result.Data is not { Rows: [var row, ..] } || !long.TryParse(row.GetValueOrDefault("credits"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long credits))
            return null;
        _cache.Set(key, credits, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) });
        return credits;
    }

    // The list alone, every 10 s: 204 while it's the same
    public async Task<IActionResult> OnGetListAsync()
    {
        await LoadAsync();
        List();
        return new ChangedPartial(Partial("_ServerList", this));
    }

    private void List()
    {
        Q = (Q ?? "").Trim();
        Mode = Mode ?? "";
        Sort = Sort is { Length: <= 12 } s && System.Text.RegularExpressions.Regex.IsMatch(s, "^-?[a-z]*$") ? s : "";
        Modes = Servers.Select(v => v.Status?.Mode.Label).Where(m => !string.IsNullOrEmpty(m)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList()!;
        // The places and tags only filter when the list offers them (two or more places; a tag a server has)
        var entries = _store.Current.Servers.Where(s => Servers.Any(v => v.Name == s.Name)).ToList();
        Places = ServerPlaces.Used(entries);
        Region = Regions && Places.Any(p => p.Id == Region) ? Region : "";
        Tag = (Tag ?? "").Trim() is { Length: > 0 } tag && !Single && entries.Any(s => s.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) ? tag : "";
        int Players(ServerView v) => v.Online ? v.Status?.Players ?? 0 : 0;
        var rows = Servers
            .Where(v => ServerPlaces.In(Entry(v), Region) && (Tag.Length == 0 || Entry(v)?.Tags.Contains(Tag, StringComparer.OrdinalIgnoreCase) == true))
            .Where(v => Q.Length == 0 || ServerNames.Label(v.Name).Contains(Q, StringComparison.OrdinalIgnoreCase) || v.Name.Contains(Q, StringComparison.OrdinalIgnoreCase)
                || (v.Status?.Mode.Label ?? "").Contains(Q, StringComparison.OrdinalIgnoreCase) || (v.Status?.Map.Name ?? "").Contains(Q, StringComparison.OrdinalIgnoreCase)
                || (v.Status?.Map.Label ?? "").Contains(Q, StringComparison.OrdinalIgnoreCase))
            .Where(v => Mode.Length == 0 || string.Equals(v.Status?.Mode.Label, Mode, StringComparison.OrdinalIgnoreCase))
            .Where(v => !On || Players(v) > 0);
        bool desc = Sort.StartsWith('-');
        rows = Sort.TrimStart('-') switch
        {
            "name" => desc ? rows.OrderByDescending(v => ServerNames.Label(v.Name), StringComparer.OrdinalIgnoreCase) : rows.OrderBy(v => ServerNames.Label(v.Name), StringComparer.OrdinalIgnoreCase),
            "mode" => desc ? rows.OrderByDescending(v => v.Status?.Mode.Label ?? "") : rows.OrderBy(v => v.Status?.Mode.Label ?? ""),
            "map" => desc ? rows.OrderByDescending(v => v.Status?.Map.Label ?? "") : rows.OrderBy(v => v.Status?.Map.Label ?? ""),
            "players" when !desc => rows.OrderBy(v => Players(v)).ThenBy(v => v.Online ? 0 : 1),
            // Busiest first; offline last; then by name, so the order holds still
            _ => rows.OrderByDescending(v => Players(v)).ThenBy(v => v.Online ? 0 : 1).ThenBy(v => ServerNames.Label(v.Name), StringComparer.OrdinalIgnoreCase)
        };
        var list = rows.ToList();
        Total = list.Count;
        P = Math.Clamp(P, 1, Pages);
        Rows = list.Skip((P - 1) * PageSize).Take(PageSize).ToList();
        // One server: the banner alone, in place of a one-row list (once it has reported, so there's a map to show)
        if (Single)
        {
            if (Servers[0].Status != null)
                (Featured, FeaturedWhy) = (Servers[0], Servers[0].Online ? "online" : "offline");
            StaffLink(Servers[0]);
            return;
        }
        // The banner over the list, on the plain first page while any server is up: the busiest one while someone plays
        var playing = Servers.Where(v => v.Online && v.Status is { Players: > 0 }).ToList();
        bool plain = P == 1 && Q.Length == 0 && Mode.Length == 0 && !On && Region.Length == 0 && Tag.Length == 0;
        if (plain && playing.Count > 0)
            (Featured, FeaturedWhy) = (playing.OrderByDescending(v => v.Status!.Players).ThenBy(v => ServerNames.Label(v.Name), StringComparer.OrdinalIgnoreCase).First(), "busiest");
        // Everyone's away: the server played most this week instead (its player samples added up), so the top isn't bare
        if (plain && playing.Count == 0)
        {
            var week = Servers.Where(v => v.Online && v.Status != null)
                .Select(v => (View: v, Week: WeekOf(v.Name)))
                .Where(s => s.Week.Total > 0)
                .OrderByDescending(s => s.Week.Total).ThenBy(s => ServerNames.Label(s.View.Name), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (week.View != null)
                (Featured, FeaturedWeekPeak, FeaturedWhy) = (week.View, week.Week.Peak, "week");
            // Nobody all week: the first one up, by name, so the banner shows whenever a server is online
            else if (Servers.Where(v => v.Online && v.Status != null).OrderBy(v => ServerNames.Label(v.Name), StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } first)
                (Featured, FeaturedWhy) = (first, "featured");
        }
        foreach (ServerView view in Rows)
            StaffLink(view);
        StaffLink(Featured);
    }

    // Staff: the button beside Connect, Manage or else Moderate
    private void StaffLink(ServerView? view)
    {
        if (view == null || !Rights.TryGetValue(view.Name, out Access? access))
            return;
        if (access.CanManage || access.CanAdminister)
            StaffLinks[view.Name] = ($"/servers/{Uri.EscapeDataString(view.Name)}{(access.CanManage ? "" : "/admin")}", "Manage");
        else if (access.IsStaff)
            StaffLinks[view.Name] = ($"/moderate?server={Uri.EscapeDataString(view.Name)}", "Moderate");
    }

    public string? AvatarOf(string steamId) => _steam.KnownAvatar(steamId);

    // ---------- The community strip: signs of life across every server ----------

    public (int Count, List<History.PlayerRecord> Latest) NewFaces { get; private set; }
    public List<(History.PlayerRecord Player, long Seconds)> Regulars { get; private set; } = new();

    private async Task CommunityAsync()
    {
        // The week's newest and most played (the first 64 of each), read once a minute. Hidden profiles are left out here, so
        // one hidden a moment ago is gone at once; when so many are hidden that the 64 run out, the history is asked instead
        const int First = 64;
        DateTimeOffset since = PanelTime.StartOfWeek(DateTimeOffset.UtcNow);
        var fresh = Kept("home:new", () => _history.NewSince(since, First, _ => false));
        NewFaces = (fresh.Count, fresh.Latest.Where(p => !_prefs.IsHidden(p.SteamId)).Take(8).ToList());
        if (NewFaces.Latest.Count < 8 && fresh.Latest.Count < fresh.Count)
            NewFaces = _history.NewSince(since, 8, _prefs.IsHidden);
        var top = Kept("home:regulars", () => _history.TopThisWeek(First, _ => false));
        Regulars = top.Where(r => !_prefs.IsHidden(r.Player.SteamId)).Take(3).ToList();
        if (Regulars.Count < 3 && top.Count == First)
            Regulars = _history.TopThisWeek(3, _prefs.IsHidden);
        // Their Steam pictures: the ones not known yet are asked for, and the page waits at most 1.5 s for them (the rest
        // show next time; Steam's answers are kept 6 hours)
        var missing = NewFaces.Latest.Select(p => p.SteamId).Concat(Regulars.Select(r => r.Player.SteamId))
            .Distinct().Where(id => _steam.KnownAvatar(id) == null).Take(11).Select(id => _steam.AvatarAsync(id)).ToList();
        if (missing.Count > 0)
            await Task.WhenAny(Task.WhenAll(missing), Task.Delay(1500));
    }

    // ---------- The carousel, the game modes and what we offer (Site settings, Appearance) ----------

    public SiteLook Look => _store.Current.Site;

    // The ranks' top 3 (someone hidden has no place, Ranks), and the most points a mission of each level gives
    public List<(string Place, string SteamId, string Name, int Points)> Leaders { get; private set; } = new();
    public List<(string Level, int Points)> Rewards { get; private set; } = new();

    // The slides there's something for. With nobody to show yet, the player's one still has the Discord button
    public List<string> Slides
    {
        get
        {
            var slides = new List<string>();
            if (Look.HomePlayer && Regulars.Count > 0)
                slides.Add("player");
            if (Look.HomeBoard && Leaders.Count > 0)
                slides.Add("board");
            if (Look.HomeMissions && (MyToday is { Count: > 0 } || Rewards.Count > 0))
                slides.Add("missions");
            if (slides.Count == 0 && Look.HomePlayer && Discord != null)
                slides.Add("player");
            return slides;
        }
    }

    private async Task CarouselAsync()
    {
        if (!_ranks.Ready || !Look.HomeBoard && !Look.HomeMissions)
            return;
        Task limit = Task.Delay(Waiting.Extras);   // The page goes without what a server is late with
        var board = Look.HomeBoard ? _ranks.BoardAsync("ranks", "", 1) : Task.FromResult(new CommandResult(false, ""));
        var pool = Look.HomeMissions ? _ranks.PoolAsync() : Task.FromResult<List<Ranks.Mission>?>(null);
        if ((await board.Within(limit))?.Data is { } top)
            Leaders = top.Rows.Where(row => Format.Medal(row.GetValueOrDefault("place")) != null && row.GetValueOrDefault("steamid") is { Length: > 0 }).Take(3).Select(row =>
            {
                string id = row["steamid"]!;
                string name = row.GetValueOrDefault("name") is { Length: > 0 } named ? named : _history.Player(id)?.Name is { Length: > 0 } seen ? seen : _steam.KnownName(id) ?? id;
                return (row["place"]!, id, name, int.TryParse(row.GetValueOrDefault("points"), System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture, out int points) ? points : 0);
            }).ToList();
        if (await pool.Within(limit) is { } missions)
            Rewards = new[] { "easy", "medium", "hard", "weekly" }.Select(level => (Level: level, Points: missions.Where(m => m.Difficulty == level).Select(m => m.Reward).DefaultIfEmpty().Max()))
                .Where(r => r.Points > 0).ToList();
        var faces = Leaders.Where(l => _steam.KnownAvatar(l.SteamId) == null).Select(l => _steam.AvatarAsync(l.SteamId)).ToList();
        if (faces.Count > 0)
            await Task.WhenAny(Task.WhenAll(faces), limit);
    }

    // Every game mode of every server: how many maps it has, a picture of one of them (each mode its own, while there are enough),
    // and the busiest server that's playing it now. Those come first, then the servers' own order
    public sealed record ModeCard(string Label, int Maps, string? Picture, ServerView? On);
    public List<ModeCard> GameModes { get; private set; } = new();
    public int GameMaps { get; private set; }
    public bool Switches { get; private set; }   // A server has more than one

    private void ListModes()
    {
        if (!Look.HomeModes)
            return;
        var found = new Dictionary<string, (string Label, List<string> Maps, ServerView? On)>(StringComparer.OrdinalIgnoreCase);
        foreach (ServerView view in Servers)
        {
            if (view.Status is not { } status)
                continue;
            Switches |= status.Modes.Count > 1;
            var modes = status.Modes.Select(m => (m.Name, m.Label, Maps: (m.DefaultMap is { Length: > 0 } first ? new[] { first } : []).Concat(m.Maps)));
            if (status.Mode.Name.Length > 0 && !status.Modes.Any(m => m.Name.Equals(status.Mode.Name, StringComparison.OrdinalIgnoreCase)))
                modes = modes.Append((status.Mode.Name, status.Mode.Label, new[] { status.Map.Name }));   // A mode its list leaves out
            foreach (var (name, label, maps) in modes)
            {
                var (kept, all, on) = found.GetValueOrDefault(name, (label, new(), null));
                all.AddRange(maps.Where(map => map.Length > 0).Except(all, StringComparer.OrdinalIgnoreCase).ToList());
                if (view.Online && name.Equals(status.Mode.Name, StringComparison.OrdinalIgnoreCase) && status.Players > (on?.Status?.Players ?? -1))
                    on = view;
                found[name] = (kept, all, on);
            }
        }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        GameModes = found.Values.OrderByDescending(m => m.On?.Status?.Players ?? -1).Select(m =>
        {
            string? map = m.Maps.FirstOrDefault(map => !used.Contains(map) && _maps.UrlFor(map) != null) ?? m.Maps.FirstOrDefault(map => _maps.UrlFor(map) != null);
            if (map != null)
                used.Add(map);
            return new ModeCard(m.Label, m.Maps.Count, _maps.UrlFor(map), m.On);
        }).ToList();
        GameMaps = found.Values.SelectMany(m => m.Maps).Distinct(StringComparer.OrdinalIgnoreCase).Count();
    }

    // Under the list: everyone playing over the last 7 days, all servers added up, and the maps they played most this week
    public List<(DateTimeOffset At, int Players, int Max)> Everyone { get; private set; } = new();
    public List<History.MapTotal> TopMaps { get; private set; } = new();

    // The featured server, and its map at full size as on its own page
    public ServerView? Featured { get; private set; }
    public int? FeaturedWeekPeak { get; private set; }   // Set when it's the most played this week, not the busiest now
    public string FeaturedWhy { get; private set; } = "";   // busiest, week, featured; online or offline when it's the only server
    public bool Single => All == 1;   // One server the viewer can see: the banner stands in for the list and its search
    public bool Solo => Single && Featured != null;
    public string? BannerFor(string map) =>
        _backgrounds.Pictures().FirstOrDefault(b => b.Map.Equals(map, StringComparison.OrdinalIgnoreCase))?.Url ?? _maps.WideFor(map) ?? _maps.UrlFor(map);

    private async Task LoadAsync()
    {
        Servers = _store.Current.Servers
            .Where(server => Viewer == null || Viewer.CanUse(server.Name))
            .Select(server => _registry.Get(server.Name))
            .ToList();
        if (Viewer != null)
            foreach (var (name, access) in await AccessForAll(Servers.Select(view => view.Name)))
                Rights[name] = access;
    }

    // What the home page reads from the history files, kept a minute: every visit and refresh meanwhile shares it
    private T Kept<T>(string key, Func<T> read) => _cache.GetOrCreate(key, entry =>
    {
        entry.Size = 1;   // The shared cache has a size (Program.cs)
        entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
        return read();
    })!;

    // A server's last 7 days of player counts, added up: this week's (from Monday) and their peak, the average in every 10
    // minutes (the graph), and the samples by hour of the day in the panel's own time (the busy hours)
    private sealed record WeekCounts(long Total, int Peak, Dictionary<long, double> Slots, double[] ByHour, int[] Samples);
    private const long Slot = 600;

    private WeekCounts WeekOf(string server) => WeekOf(server, PanelTime.Zone);

    // Kept per zone, so a new time zone in Site settings shows at once
    private WeekCounts WeekOf(string server, TimeZoneInfo zone) => Kept($"home:week:{server.ToLowerInvariant()}:{zone.Id}", () =>
    {
        DateTimeOffset now = DateTimeOffset.UtcNow, monday = PanelTime.StartOfWeek(now);
        var counts = _history.Counts(server, now.AddDays(-7));
        var thisWeek = counts.Where(c => c.At >= monday).ToList();
        var byHour = new double[24];
        var samples = new int[24];
        foreach (var (at, players, _) in counts)
        {
            int hour = TimeZoneInfo.ConvertTime(at, zone).Hour;
            byHour[hour] += players;
            samples[hour]++;
        }
        return new WeekCounts(thisWeek.Sum(c => (long)c.Players), thisWeek.Count > 0 ? thisWeek.Max(c => c.Players) : 0,
            counts.GroupBy(c => c.At.ToUnixTimeSeconds() / Slot).ToDictionary(slot => slot.Key, slot => slot.Average(c => c.Players)), byHour, samples);
    });

    private async Task LinesAsync()
    {
        DateTimeOffset monday = PanelTime.StartOfWeek(DateTimeOffset.UtcNow);
        var live = Servers.Where(s => s.Online && s.Status != null).ToList();
        Online = live.Sum(s => s.Status!.Players);
        Week = Kept("home:seen", () => _history.SeenSince(monday));
        if (live.Count > 1 && live.Max(s => s.Status!.Players) > 0)
            Busiest = live.OrderByDescending(s => s.Status!.Players).First().Name;

        // The three busiest hours in a row over the last week, every server added up, in the panel's own time
        var byHour = new double[24];
        var samples = new int[24];
        // For the graph: each server's average in every 10 minutes, added up (servers report at different moments)
        var together = new SortedDictionary<long, double>();
        foreach (ServerView server in Servers)
        {
            WeekCounts week = WeekOf(server.Name);
            foreach (var (slot, players) in week.Slots)
                together[slot] = together.GetValueOrDefault(slot) + players;
            for (int hour = 0; hour < 24; hour++)
            {
                byHour[hour] += week.ByHour[hour];
                samples[hour] += week.Samples[hour];
            }
        }
        Everyone = together.Select(t => (DateTimeOffset.FromUnixTimeSeconds(t.Key * Slot + Slot / 2), (int)Math.Round(t.Value), 0)).ToList();
        var names = Servers.Select(s => s.Name).ToList();
        TopMaps = Kept("home:maps:" + string.Join('|', names).ToLowerInvariant(), () => _history.TopMaps(names, monday, 5))
            .Where(m => m.Seconds >= 60).ToList();   // Not "0 min"
        if (samples.Sum() >= 24 * 6)
        {
            double Avg(int h) => samples[h % 24] == 0 ? 0 : byHour[h % 24] / samples[h % 24];
            int start = Enumerable.Range(0, 24).MaxBy(h => Avg(h) + Avg(h + 1) + Avg(h + 2));
            if (Avg(start) + Avg(start + 1) + Avg(start + 2) >= 1)
            {
                string from = Hour(start), to = Hour(start + 3);
                // "8–11 pm" rather than "8 pm–11 pm" when both ends share am or pm
                if (from.Length > 3 && to.Length > 3 && from[^3..] == to[^3..] && from[^3..] is " am" or " pm")
                    from = from[..^3];
                BusyHours = $"{from}–{to}";
            }
        }

        if (Viewer == null)
            return;
        Me = _history.Player(Viewer.SteamId);
        if (Me != null)
        {
            MyPlayed = _history.Seconds(Me);
            MyServer = _history.OnlineNow(Viewer.SteamId)?.Server;
        }
    }

    private static string Hour(int hour)
    {
        hour %= 24;
        // 24-hour time outside English, as most of the panel's languages write it
        if (GmmPanel.Data.Lang.Current != "en")
            return $"{hour:00}:00";
        return hour == 0 ? "12 am" : hour < 12 ? $"{hour} am" : hour == 12 ? "12 pm" : $"{hour - 12} pm";
    }
}
