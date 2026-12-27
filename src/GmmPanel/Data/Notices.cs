using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using GmmPanel.Agents;
using GmmPanel.Auth;
using Microsoft.Data.Sqlite;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Data;

// A signed-in person's own notices, for the bell: a new ban, mute, gag or warning (from CS2-SimpleAdmin's records, however
// it was given), one that ended or was lifted, a new role (or losing one), an appeal or report answered, and a kick
// done through the panel (a kick in game leaves no record the panel can read). Also a new VIP, one that ends soon or ended, a
// higher rank, missions finished, a Store item that runs out soon, and a staff comment on what they wrote (the ticket page
// adds that one as it's sent). What the servers say is read by the bell at most every 2 minutes, and less often while
// nothing changes for them (4, 8, then every 10); their answered appeals and reports are the panel's own, so the bell looks
// at those every time. The first check only notes where things stand, so nobody gets a pile of old news.
// Kept in memory, and in panel.db: a notices row per person (where things stood, as JSON) and a notices_items row per notice.
// Before panel.db it was notices.json: imported, then deleted.
public sealed class Notices
{
    private const int Keep = 30;   // Newest notices kept per person
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(10);   // The gap that quiet checks grow to
    private static readonly TimeSpan PageWait = TimeSpan.FromSeconds(2);   // As Access's quick answer
    private static readonly TimeSpan Sweep = TimeSpan.FromMinutes(10);     // How often finished checks are let go of
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // A person's row: all but their notices, which have rows of their own
    private static readonly JsonSerializerOptions StateJson = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { info => { if (info.Type == typeof(Person)) info.Properties.Remove(info.Properties.Single(p => p.Name == "items")); } }
        }
    };
    private readonly object _lock = new();
    private readonly Dictionary<string, Person> _people;
    private readonly PublicData _data;
    private readonly Tickets _tickets;
    private readonly PanelStore _store;
    private readonly Vips _vips;
    private readonly Ranks _ranks;
    private readonly Stores _stores;
    private readonly ILogger<Notices> _logger;
    private readonly Dictionary<string, Task> _checks = new();   // Under _lock: each person's latest check, one at a time
    private readonly TimeProvider _time;
    private long _swept;      // Under _lock: when finished ones last went from _checks (_time's timestamp)

    public Notices(PanelStore store, PublicData data, Tickets tickets, Vips vips, Ranks ranks, Stores stores, ILogger<Notices> logger, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _swept = _time.GetTimestamp();
        _logger = logger;
        _store = store;
        _vips = vips;
        _ranks = ranks;
        _stores = stores;
        _data = data;
        _tickets = tickets;
        store.Db.Ensure("notices", """
            CREATE TABLE notices (steam_id TEXT PRIMARY KEY, state TEXT NOT NULL);
            CREATE TABLE notices_items (steam_id TEXT NOT NULL REFERENCES notices (steam_id) ON DELETE CASCADE, id TEXT NOT NULL, at INTEGER NOT NULL,
                kind TEXT NOT NULL, text TEXT NOT NULL, value TEXT NOT NULL, link TEXT NOT NULL, read INTEGER NOT NULL, PRIMARY KEY (steam_id, id));
            """);
        string file = Path.Combine(store.DataDirectory, "notices.json");
        store.Db.Import("notices", "notices.json", (c, t) =>
        {
            PanelDb.Execute(c, t, "DELETE FROM notices_items; DELETE FROM notices");
            foreach (var (steamId, p) in JsonFile.Load<Dictionary<string, Person>>(file, Json, logger))
                if (p != null)
                {
                    p.Items ??= new();
                    Rows(c, t, steamId, p, state: true);
                }
        });
        _people = Load(store.Db);
    }

    public sealed class Person
    {
        public DateTimeOffset? Checked { get; set; }               // When the servers were last read for them
        public int Quiet { get; set; }                             // Checks in a row that found nothing new: the next waits longer
        public DateTimeOffset? TicketsChecked { get; set; }        // When their appeals and reports were last looked at (null: at Checked)
        public string Role { get; set; } = "";
        public Dictionary<string, string> Records { get; set; } = new();   // "bans|MUTE|<created>|<reason>" -> status
        // The lists of records read at least once: a list's first read only notes what's in it. Null for someone from before
        // this was kept (2.7.0), whose next read notes too
        public HashSet<string>? Lists { get; set; }
        // Null until first read, which only notes where things stand
        public Dictionary<string, KnownVip>? Vips { get; set; }   // By group
        public int? Rank { get; set; }                             // Its number on the ladder, higher is better
        public HashSet<string>? Missions { get; set; }             // Finished ones
        public HashSet<string> Expiring { get; set; } = new();     // Store items they were told about: "<id>|<end>"
        public DateTimeOffset? StoreChecked { get; set; }
        public List<Notice> Items { get; set; } = new();
    }

    public sealed class KnownVip
    {
        public DateTimeOffset? Ends { get; set; }
        public bool Told { get; set; }   // That it ends soon
    }

    // Kind: ban, mute, warn, ended, role, ticket, kick, vip, vipend, rank, mission, store. Text is in English and translated when shown (T), with Value
    // filled into its {0}.
    public sealed record Notice(string Id, DateTimeOffset At, string Kind, string Text, string Value, string Link, bool Read);

    public List<Notice> For(string steamId)
    {
        lock (_lock)
            return _people.TryGetValue(steamId, out Person? p) ? p.Items.Where(Offered).OrderByDescending(n => n.At).ToList() : new();
    }

    public int Unread(string steamId)
    {
        lock (_lock)
            return _people.TryGetValue(steamId, out Person? p) ? p.Items.Where(Offered).Count(n => !n.Read) : 0;
    }

    // What a switched-off feature said stays out of the bell until it's back on
    private bool Offered(Notice n) => n.Kind switch { "vip" or "vipend" => Features.On(_store.Current, "vip"), "rank" or "mission" => Features.On(_store.Current, "ranks"), "store" => Features.On(_store.Current, "store"), _ => true };

    public void MarkRead(string steamId)
    {
        lock (_lock)
        {
            if (!_people.TryGetValue(steamId, out Person? p) || p.Items.All(n => n.Read))
                return;
            _store.Db.Write((c, t) => PanelDb.Execute(c, t, "UPDATE notices_items SET read = 1 WHERE steam_id = @id AND read = 0", ("@id", steamId)));
            p.Items = p.Items.Select(n => n with { Read = true }).ToList();
        }
    }

    // The bell's "Clear all": their notices go, what they're about stays (new ones still come, Records keeps what was seen)
    public void Clear(string steamId)
    {
        lock (_lock)
        {
            if (!_people.TryGetValue(steamId, out Person? p) || p.Items.Count == 0)
                return;
            _store.Db.Write((c, t) => PanelDb.Execute(c, t, "DELETE FROM notices_items WHERE steam_id = @id", ("@id", steamId)));
            p.Items = new();
        }
    }

    // From the panel's own commands: a kick it sent (CommandService)
    public void Add(string steamId, string kind, string text, string value, string link)
    {
        lock (_lock)
        {
            if (!_people.TryGetValue(steamId, out Person? p))
                return;   // Only people who use the panel get notices
            Push(p, kind, text, value, link);
            p.Quiet = 0;   // More often follows (a kick, then a ban): the servers are read again soon
            try
            {
                Save(steamId, p, state: false);
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
            {
                // The command worked, and their bell has it until the panel restarts. The next save tries again
                _logger.LogWarning("A notice couldn't be saved: {Error}", error.Message);
            }
        }
    }

    // People who haven't used the panel since then: their notices and where things stood go (DataCleanup). Should one come back,
    // their first look notes where things stand, as for anyone new. How many went
    public int Prune(DateTimeOffset cut)
    {
        lock (_lock)
        {
            var gone = _people.Where(p => !(p.Value.Checked >= cut || p.Value.TicketsChecked >= cut)).Select(p => p.Key).ToList();
            if (gone.Count > 0)
                _store.Db.Write((c, t) =>
                {
                    foreach (string steamId in gone)
                        PanelDb.Execute(c, t, "DELETE FROM notices WHERE steam_id = @id", ("@id", steamId));   // notices_items goes with it
                });
            foreach (string steamId in gone)
                _people.Remove(steamId);
            return gone.Count;
        }
    }

    // For the bell, a page: waits at most PageWait for the check, then shows what's known. A slow or hung server's answers
    // still land, for the bell's next look, and one check runs per person at a time. access: their highest role, or null
    // while it isn't known (their role is then left as it was)
    public async Task CheckQuickAsync(PanelUser user, Access? access)
    {
        Task check;
        lock (_lock)
        {
            LetGo();
            if (!_checks.TryGetValue(user.SteamId, out check!) || check.IsCompleted)
                _checks[user.SteamId] = check = Task.Run(async () =>
                {
                    Visitor.Address = null;   // The bell's own look, not something they asked for
                    try
                    {
                        await CheckAsync(user, access);
                    }
                    catch (Exception e)
                    {
                        _logger.LogWarning(e, "Couldn't check a person's notices");
                    }
                });
        }
        await Task.WhenAny(check, Task.Delay(PageWait));
    }

    // Under _lock, every few minutes (or now): the finished checks go, so people who stopped coming aren't held. A check
    // still running stays until it's done
    private void LetGo(bool now = false)
    {
        if (!now && _time.GetElapsedTime(_swept) < Sweep)
            return;
        _swept = _time.GetTimestamp();
        foreach (string done in _checks.Where(c => c.Value.IsCompleted).Select(c => c.Key).ToList())
            _checks.Remove(done);
    }

    // For tests: how many checks are held, and letting go of the finished ones without waiting for the clock
    internal int Held
    {
        get
        {
            lock (_lock)
                return _checks.Count;
        }
    }

    internal void LetGoNow()
    {
        lock (_lock)
            LetGo(now: true);
    }

    // How long after a read of the servers the next one waits: 2 minutes after news, then twice as long each time nothing
    // came, up to 10
    internal static TimeSpan Gap(int quiet) => TimeSpan.FromTicks(Math.Min(Longest.Ticks, Every.Ticks << Math.Clamp(quiet, 0, 3)));

    // Whether that's less than this long ago. These times are kept over a restart, so they're the clock's: one that lies ahead
    // was written by a clock that has been put back since, and counts as long ago rather than hold the next look up until then
    private bool Within(TimeSpan gap, DateTimeOffset? at) => at is { } then && _time.GetUtcNow() - then is var ago && ago >= TimeSpan.Zero && ago < gap;

    // GameModeManager says when a ban or mute was made in UTC, and before that in the game server's own time zone. After such
    // an update each record comes with another time, the rest of its key the same, and none of them is news. Which one each is
    // now (its key before, its key now), or null when none moved: the difference that the most of them share goes first (a
    // time zone moves them all alike, so several for one reason on one day still find their own), then the next, as summer
    // time's differs by an hour. What a zone can be apart: whole quarters of an hour, up to 14 hours
    internal static Dictionary<string, string>? Moved(IReadOnlyCollection<string> known, IReadOnlyCollection<string> now)
    {
        if (known.All(now.Contains) || now.All(known.Contains))
            return null;
        var left = known.Select(Made).OfType<(string Record, DateTime At, string Key)>().ToList();
        var open = now.Select(Made).OfType<(string Record, DateTime At, string Key)>().ToDictionary(r => (r.Record, r.At), r => r.Key);
        var same = new Dictionary<string, string>();
        while (left.SelectMany(old => open.Keys.Where(r => r.Record == old.Record).Select(r => r.At - old.At))
            .Where(apart => apart.Duration() <= TimeSpan.FromHours(14) && apart.Ticks % TimeSpan.FromMinutes(15).Ticks == 0)
            .GroupBy(apart => apart).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Duration()).ThenBy(g => g.Key).FirstOrDefault() is { Key: var shift })
            left.RemoveAll(old =>
            {
                if (!open.Remove((old.Record, old.At + shift), out string? key))
                    return false;
                same[old.Key] = key;
                return true;
            });
        return same.Any(r => r.Key != r.Value) ? same : null;
    }

    // A record's key ("bans|MUTE|<created>|<reason>") without its time, and that time
    private static (string Record, DateTime At, string Key)? Made(string key) =>
        key.Split('|', 4) is [var list, var type, var created, var reason]
        && DateTime.TryParseExact(created, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at)
            ? ($"{list}|{type}|{reason}", at, key) : null;

    // What's new for this person: their answered appeals and reports at every look, and what the servers say once it's due
    private async Task CheckAsync(PanelUser user, Access? access)
    {
        Person p;
        lock (_lock)
        {
            if (!_people.TryGetValue(user.SteamId, out p!))
                _people[user.SteamId] = p = new Person();
            if (Within(Gap(p.Quiet), p.Checked))
            {
                if (CheckTickets(user.SteamId, p, first: false))
                    Save(user.SteamId, p);
                return;
            }
        }
        bool first = p.Checked == null;

        // CS2-SimpleAdmin's records about them: new ones, and ones that stopped being active. Only a list that was really
        // read says anything: with no server connected (the panel just started) or no answer, what was known stays
        var read = new HashSet<string>();
        var records = new Dictionary<string, (string List, string Type, string Status, string Length, string Reason)>();
        foreach (string list in new[] { "bans", "mutes", "warns" })
        {
            if (!_data.Offers("simpleadmin", list))
                continue;
            CommandResult result = await _data.OwnAsync("simpleadmin", list, user.SteamId);
            if (!result.Ok || result.Data == null)
                continue;
            read.Add(list);
            foreach (var row in result.Data.Rows)
            {
                string type = row.GetValueOrDefault("type") ?? "";
                string key = $"{list}|{type}|{row.GetValueOrDefault("created")}|{row.GetValueOrDefault("reason")}";
                records[key] = (list, type, (row.GetValueOrDefault("status") ?? "").ToUpperInvariant(), row.GetValueOrDefault("length") ?? "", row.GetValueOrDefault("reason") ?? "");
            }
        }

        // These read nothing while their feature is off
        var (vips, vipsKnown) = await _vips.KnownAsync(user);
        Ranks.Standing? rank = await _ranks.OfAsync(user.SteamId);
        var missions = rank is { HasMissions: true } ? (await _ranks.MissionsAsync(user.SteamId))?.Where(m => m.Done).ToList() : null;
        var expiring = await ExpiringAsync(user, p);

        lock (_lock)
        {
            if (_people.GetValueOrDefault(user.SteamId) != p)
                return;   // Gone meanwhile (Prune): not brought back
            DateTimeOffset mark = _time.GetUtcNow();   // What's pushed from here on is this check's news
            CheckVips(p, vips, vipsKnown);
            if (int.TryParse(rank?.Number, out int number))
            {
                if (p.Rank is { } had && number > had)
                    Push(p, "rank", "You ranked up to {0}.", rank!.Rank, "/profile");
                p.Rank = number;
            }
            if (missions != null)
            {
                // Not by its words, which are in the language the page was read in
                var done = missions.Select(m => (Mission: m, Key: $"{m.Difficulty}|{m.Target}|{m.Reward}|{m.Icon}|{m.Ends?.ToUnixTimeSeconds()}")).ToList();
                if (p.Missions != null)
                    foreach (var (mission, _) in done.Where(d => !p.Missions.Contains(d.Key)))
                        Push(p, "mission", "Mission done. {0}", mission.Text, "/profile#missions");
                p.Missions = done.Select(d => d.Key).ToHashSet();
            }
            foreach (var (key, name) in expiring)
                if (p.Expiring.Add(key))
                    Push(p, "store", "{0} from the store runs out soon.", name, "/store?show=mine");

            if (Moved(p.Records.Keys.Where(key => read.Contains(key[..Math.Max(0, key.IndexOf('|'))])).ToList(), records.Keys) is { } moved)
            {
                var now = moved.ToDictionary(m => m.Value, m => p.Records[m.Key]);
                foreach (var (key, status) in p.Records.Where(r => !moved.ContainsKey(r.Key)))
                    now.TryAdd(key, status);
                p.Records = now;
            }
            HashSet<string> seen = p.Lists ??= new();
            foreach (var (key, r) in records.Where(r => seen.Contains(r.Value.List)))
            {
                string what = r.List switch { "bans" => "ban", "warns" => "warn", _ => r.Type is "GAG" ? "gag" : r.Type is "SILENCE" ? "silence" : "mute" };
                string reason = r.Reason.Length > 0 ? r.Reason : "-";
                if (!p.Records.TryGetValue(key, out string? before))
                    Push(p, r.List == "bans" ? "ban" : r.List == "warns" ? "warn" : "mute", what switch
                    {
                        "ban" => "You were banned ({0}).",
                        "gag" => "You were gagged ({0}).",
                        "silence" => "You were silenced ({0}).",
                        "warn" => "You were warned ({0}).",
                        _ => "You were muted ({0})."
                    }, $"{r.Length}: {reason}".Trim(' ', ':'), "/profile");
                else if (before == "ACTIVE" && r.Status != "ACTIVE")
                    Push(p, "ended", what == "ban" ? "Your ban is over." : "Your mute or gag is over.", "", "/profile");
            }
            foreach (string gone in p.Records.Keys.Where(key => read.Contains(key[..Math.Max(0, key.IndexOf('|'))]) && !records.ContainsKey(key)).ToList())
                p.Records.Remove(gone);
            foreach (var (key, r) in records)
                p.Records[key] = r.Status;
            seen.UnionWith(read);

            // Role: only from rights known on every server of theirs, so not knowing one isn't news
            if (access != null)
            {
                string role = access.RoleName is "Visitor" ? "Player" : access.RoleName;
                if (!first && p.Role.Length > 0 && role != p.Role)
                    Push(p, "role", role == "Player" ? "You're no longer {0}." : "You're now {0}.", role == "Player" ? p.Role : role, "/profile");
                p.Role = role;
            }

            bool news = p.Items.Any(n => n.At >= mark);
            news |= CheckTickets(user.SteamId, p, first);
            p.Quiet = news ? 0 : Math.Min(p.Quiet + 1, 3);
            p.Checked = _time.GetUtcNow();
            Save(user.SteamId, p);
        }
    }

    // Under _lock: their appeals and reports answered since the last look (a first check only notes when that was). True when
    // there was one, which also brings the next read of the servers closer: an accepted appeal unbans them there.
    // Only what was answered before now counts, so one answered while this runs is told at the next look, not twice
    private bool CheckTickets(string steamId, Person p, bool first)
    {
        DateTimeOffset now = _time.GetUtcNow(), since = p.TicketsChecked ?? p.Checked ?? now;
        p.TicketsChecked = now;
        if (first)
            return false;
        bool any = false;
        foreach (var t in _tickets.By(steamId).Where(t => t.SteamId == steamId && t.HandledAt > since && t.HandledAt <= now))
        {
            Push(p, "ticket", t.Kind == "appeal"
                ? (t.Status == "ACCEPTED" ? "Your appeal was accepted." : "Your appeal was rejected.")
                : "Your report was answered.", "", "/profile?tab=tickets");
            any = true;
        }
        if (any)
            p.Quiet = 0;
        return any;
    }

    // A server that's off can't say, so one that isn't reported is kept until its end has passed. answered: every connected
    // server did; the first look waits for that, or a VIP of long ago would be news once its server is back
    private void CheckVips(Person p, List<(Vips.Vip Vip, List<string> Servers)> now, bool answered)
    {
        bool first = p.Vips == null;
        if (first && !answered)
            return;
        var known = p.Vips ??= new();
        foreach (var group in now.GroupBy(v => v.Vip.Group, StringComparer.OrdinalIgnoreCase))
        {
            // The longest, when servers differ
            DateTimeOffset? ends = group.Any(v => v.Vip.Ends == null) ? null : group.Max(v => v.Vip.Ends);
            if (!known.TryGetValue(group.Key, out KnownVip? had))
            {
                known[group.Key] = had = new KnownVip { Ends = ends };
                if (!first)
                    Push(p, "vip", "You're now {0} VIP.", group.Key, "/profile");
            }
            else if (had.Ends != ends)
            {
                if (had.Ends is { } before && (ends == null || ends > before))
                    Push(p, "vip", "Your {0} VIP was extended.", group.Key, "/profile");
                known[group.Key] = had = new KnownVip { Ends = ends };
            }
            if (!had.Told && ends is { } end && end - _time.GetUtcNow() < TimeSpan.FromDays(3))
            {
                had.Told = true;
                Push(p, "vipend", "Your {0} VIP ends soon.", group.Key, "/profile");
            }
        }
        foreach (string gone in known.Where(v => v.Value.Ends <= _time.GetUtcNow()).Select(v => v.Key).ToList())
        {
            known.Remove(gone);
            Push(p, "vipend", "Your {0} VIP has ended.", gone, "/profile");
        }
    }

    // Their Store items with under a day left, read at most once an hour
    private async Task<List<(string Key, string Name)>> ExpiringAsync(PanelUser user, Person p)
    {
        if (!Features.On(_store.Current, "store") || Within(TimeSpan.FromHours(1), p.StoreChecked))
            return new();
        p.StoreChecked = _time.GetUtcNow();
        var found = new List<(string, string)>();
        long now = _time.GetUtcNow().ToUnixTimeSeconds();
        var asked = _stores.Servers(user).Select(server => _stores.ReadAsync(user, server)).ToList();
        foreach (CommandResult store in await Task.WhenAll(asked))
            foreach (var row in store.Data?.Rows.Skip(1) ?? Enumerable.Empty<Dictionary<string, string?>>())
                if (row.GetValueOrDefault("owned") is { Length: > 0 } && long.TryParse(row.GetValueOrDefault("until"), out long until) && until > now && until - now < 86400)
                    found.Add(($"{row.GetValueOrDefault("id")}|{until}", row.GetValueOrDefault("name") ?? ""));
        return found;
    }

    private void Push(Person p, string kind, string text, string value, string link)
    {
        p.Items.Add(new Notice(Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(), _time.GetUtcNow(), kind, text, value, link, false));
        if (p.Items.Count > Keep)
            p.Items = p.Items.OrderByDescending(n => n.At).Take(Keep).ToList();
    }

    // In the reader's language. Notices saved before a text was reworded keep its old words, so those read as the new ones
    public static string Show(Notice n)
    {
        string text = Reworded.GetValueOrDefault(n.Text, n.Text);
        return n.Value.Length > 0 ? F(text, n.Kind == "role" ? T(n.Value) : n.Value) : T(text);
    }

    private static readonly Dictionary<string, string> Reworded = new(StringComparer.Ordinal)
    {
        ["Mission done: {0}"] = "Mission done. {0}"
    };

    private void Save(string steamId, Person p, bool state = true) => _store.Db.Write((c, t) => Rows(c, t, steamId, p, state));

    // A person's rows: where things stand (or, with state false, only a row for their notices when they have none yet), the
    // notices not written yet, and none of the ones trimmed. Notices go in oldest first, so ones from the same millisecond
    // still read in the order they came after a restart (Load)
    private static void Rows(SqliteConnection c, SqliteTransaction t, string steamId, Person p, bool state)
    {
        PanelDb.Execute(c, t, $"INSERT INTO notices (steam_id, state) VALUES (@id, @state) ON CONFLICT (steam_id) DO {(state ? "UPDATE SET state = @state" : "NOTHING")}",
            ("@id", steamId), ("@state", JsonSerializer.Serialize(p, StateJson)));
        PanelDb.Execute(c, t, "DELETE FROM notices_items WHERE steam_id = @id AND id NOT IN (SELECT value FROM json_each(@ids))",
            ("@id", steamId), ("@ids", JsonSerializer.Serialize(p.Items.Select(n => n.Id ?? ""))));
        using SqliteCommand insert = PanelDb.Command(c, t, """
            INSERT INTO notices_items (steam_id, id, at, kind, text, value, link, read) VALUES (@steamId, @id, @at, @kind, @text, @value, @link, @read)
            ON CONFLICT (steam_id, id) DO NOTHING
            """, ("@steamId", steamId), ("@id", ""), ("@at", 0L), ("@kind", ""), ("@text", ""), ("@value", ""), ("@link", ""), ("@read", false));
        foreach (Notice n in p.Items.OrderBy(n => n.At))
        {
            insert.Parameters["@id"].Value = n.Id ?? "";
            insert.Parameters["@at"].Value = n.At.ToUnixTimeMilliseconds();
            insert.Parameters["@kind"].Value = n.Kind ?? "";
            insert.Parameters["@text"].Value = n.Text ?? "";
            insert.Parameters["@value"].Value = n.Value ?? "";
            insert.Parameters["@link"].Value = n.Link ?? "";
            insert.Parameters["@read"].Value = n.Read;
            insert.ExecuteNonQuery();
        }
    }

    // Everyone's, their notices newest first: by time, then the later written first (notices from the same millisecond)
    private static Dictionary<string, Person> Load(PanelDb db) => db.Read(c =>
    {
        var people = new Dictionary<string, Person>();
        using (SqliteCommand command = PanelDb.Command(c, null, "SELECT steam_id, state FROM notices"))
        using (SqliteDataReader row = command.ExecuteReader())
            while (row.Read())
                people[row.GetString(0)] = JsonSerializer.Deserialize<Person>(row.GetString(1), StateJson) ?? new Person();
        using (SqliteCommand command = PanelDb.Command(c, null, "SELECT steam_id, id, at, kind, text, value, link, read FROM notices_items ORDER BY at DESC, rowid DESC"))
        using (SqliteDataReader row = command.ExecuteReader())
            while (row.Read())
                if (people.TryGetValue(row.GetString(0), out Person? p))
                    p.Items.Add(new Notice(row.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(2)), row.GetString(3), row.GetString(4),
                        row.GetString(5), row.GetString(6), row.GetBoolean(7)));
        return people;
    });
}
