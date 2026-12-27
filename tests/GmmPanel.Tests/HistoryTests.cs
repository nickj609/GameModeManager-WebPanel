using System.Text.Json;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// History in panel.db: places on the play-time boards (worked out once a minute, not per profile view), only the players that
// changed written, the old data/history folder imported and deleted, chat paged and searched, retention, and reads beside writes
public sealed class HistoryTests : IDisposable
{
    private const string A = "76561197960265728", B = "76561197960265729", C = "76561197960265730", Hidden = "76561197960265731";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;
    private readonly FakeTime _time = new();

    public HistoryTests()
    {
        _store = new PanelStore(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), "{}");
    }

    public void Dispose() => TestFolder.Delete(_dir);

    private History Start() => new(_store, NullLogger<History>.Instance, null, _time, () => TimeZoneInfo.Utc);

    private string Old => Path.Combine(_dir, "history");

    // A file in the old data/history folder
    private void Put(string name, string text)
    {
        string path = Path.Combine(Old, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // Lines as the old files had them
    private string Chat(string steamId, string text, TimeSpan ago) =>
        JsonSerializer.Serialize(new History.ChatLine(_time.GetUtcNow() - ago, steamId, "N" + steamId[^2..], "CT", text, false), Json) + "\n";

    private string Map(string map, TimeSpan started, TimeSpan ended, int peak) =>
        JsonSerializer.Serialize(new History.MapPlay(map, map, "Casual", _time.GetUtcNow() - started, _time.GetUtcNow() - ended, peak), Json) + "\n";

    private string Count(TimeSpan ago, int players) => $"{(_time.GetUtcNow() - ago).ToUnixTimeSeconds()},{players},10\n";

    private string Today => _time.GetUtcNow().ToString("yyyy-MM-dd");
    private string Month => _time.GetUtcNow().ToString("yyyy-MM");

    // Players as players.json had them: all-time seconds, and this week's (C's are from another week, so they don't count)
    private void Players()
    {
        string week = PanelTime.WeekOf(DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime));
        var players = new[]
        {
            new History.PlayerRecord { SteamId = A, Name = "A", Seconds = 300, Week = week, WeekSeconds = 100 },
            new History.PlayerRecord { SteamId = B, Name = "B", Seconds = 200, Week = week, WeekSeconds = 300 },
            new History.PlayerRecord { SteamId = C, Name = "C", Seconds = 100, Week = "2000-W01", WeekSeconds = 999 },
            new History.PlayerRecord { SteamId = Hidden, Name = "Hidden", Seconds = 250, Week = week, WeekSeconds = 250 }
        };
        Put("players.json", JsonSerializer.Serialize(players, Json));
    }

    private static StatusSnapshot Status(string map, params string[] players) => new()
    {
        Players = players.Length, MaxPlayers = 10, Map = new NamedItem { Name = map },
        Roster = players.Select(id => new RosterEntry { SteamId = id, Name = "P" + id[^2..] }).ToList()
    };

    [Fact]
    public void PlacesMatchTheBoards()
    {
        Players();
        using History history = Start();
        Func<string, bool> leftOff = id => id == Hidden;
        foreach (bool week in new[] { false, true })
        {
            var board = history.Board(week, leftOff);
            for (int i = 0; i < board.Count; i++)
                Assert.Equal(i + 1, history.Place(board[i].Player.SteamId, week, leftOff));
        }
        Assert.Equal(new[] { A, B, C }, history.Board(false, leftOff).Select(x => x.Player.SteamId));
        Assert.Equal(new[] { B, A }, history.Board(true, leftOff).Select(x => x.Player.SteamId));
        Assert.Null(history.Place(Hidden, false, leftOff));
        Assert.Null(history.Place(C, true, leftOff));   // No time this week
    }

    // Stats' pages come from the same boards: a page at a time, places kept when searching, and someone hidden since gone at once
    [Fact]
    public void BoardPagesMatchTheBoards()
    {
        Players();
        using History history = Start();
        var hidden = new HashSet<string> { Hidden };
        Func<string, bool> leftOff = hidden.Contains;

        var (first, total) = history.BoardPage("played", "", 1, 2, leftOff)!.Value;
        Assert.Equal(3, total);
        Assert.Equal(new[] { (A, 1), (B, 2) }, first.Select(r => (r.Player.SteamId, r.Place)));
        Assert.Equal(300, first[0].Value);
        var (second, _) = history.BoardPage("played", "", 2, 2, leftOff)!.Value;
        Assert.Equal((C, 3), (Assert.Single(second).Player.SteamId, second[0].Place));
        Assert.Equal(new[] { B, A }, history.BoardPage("week", "", 1, 25, leftOff)!.Value.Rows.Select(r => r.Player.SteamId));
        // Found by name or SteamID, at their place on the whole board
        Assert.Equal(2, Assert.Single(history.BoardPage("played", "b", 1, 25, leftOff)!.Value.Rows).Place);
        Assert.Equal(3, Assert.Single(history.BoardPage("played", C, 1, 25, leftOff)!.Value.Rows).Place);
        Assert.Equal(4, history.BoardPage("newest", "", 1, 25, _ => false)!.Value.Total);
        Assert.Null(history.BoardPage("maps", "", 1, 25, leftOff));

        hidden.Add(A);   // Hidden since: off this page at once, though the places wait for the next minute
        Assert.Equal(new[] { B, C }, history.BoardPage("played", "", 1, 25, leftOff)!.Value.Rows.Select(r => r.Player.SteamId));
    }

    [Fact]
    public void PlacesFollowWhoIsLeftOff()
    {
        Players();
        using History history = Start();
        var hidden = new HashSet<string>();
        Func<string, bool> leftOff = hidden.Contains;
        Assert.Equal(1, history.Place(A, false, leftOff));
        Assert.Equal(3, history.Place(B, false, leftOff));   // Behind A and Hidden, who shows here
        hidden.Add(A);
        Assert.Null(history.Place(A, false, leftOff));      // Hidden since: no place at once
        Assert.Equal(2, history.Place(B, false, id => id == Hidden));   // Another rule is worked out on its own
    }

    // Players, counts, chat and the map log all come back after a restart; no files are written
    [Fact]
    public void ARestartReadsEverythingBack()
    {
        using (History history = Start())
        {
            history.OnStatus("main", Status("de_dust2", A));
            history.OnStatus("main", Status("de_mirage", A, B));   // dust2 ended: into the map log
            history.OnChat("main", new ChatMessage { SteamId = A, Name = "A", Text = "gg", TeamOnly = true });
            history.OnOffline("main");
        }   // Stopping writes the players that changed
        Assert.False(Directory.Exists(Old));

        using History again = Start();
        History.PlayerRecord a = again.Player(A)!;
        Assert.Equal("P28", a.Name);
        Assert.Equal("main", Assert.Single(a.Servers));
        Assert.Equal(1, again.Player(B)?.Sessions);
        Assert.Equal(2, again.All().Count);
        Assert.Equal(1, Assert.Single(again.Counts("main", _time.GetUtcNow().AddHours(-1))).Players);   // One sample in 5 minutes
        History.ChatLine line = Assert.Single(again.Chat("main", null, "", 1, 25).Rows);
        Assert.Equal(("gg", A, true, "main"), (line.Text, line.SteamId, line.TeamOnly, line.Server));
        Assert.Equal(new[] { "de_mirage", "de_dust2" }, again.RecentMaps("main", 10).Select(m => m.Map));   // mirage ended as the panel stopped
    }

    // A save writes the players that changed, not everyone
    [Fact]
    public void SaveWritesOnlyThePlayersThatChanged()
    {
        Players();
        using History history = Start();
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, "UPDATE history_players SET name = 'Edited'"));
        history.OnStatus("main", Status("de_dust2", A));
        history.Save();
        Assert.Equal("P28,Edited,Edited,Edited", _store.Db.Read(c => PanelDb.Scalar<string>(c, null, "SELECT group_concat(name) FROM (SELECT name FROM history_players ORDER BY steamid)")));
    }

    // The folder an older panel kept: every kind of file goes in, for every server (and "_"), and then the folder is deleted,
    // with the .tmp an unfinished save left
    [Fact]
    public void ImportsTheOldHistoryFolderAndDeletesIt()
    {
        Players();
        Put("players.json.tmp", "[");
        Put($"main/counts-{Month}.csv", Count(TimeSpan.FromMinutes(10), 3) + Count(TimeSpan.FromMinutes(5), 4) + "not,a,sample\n");
        Put($"_/counts-{Month}.csv", Count(TimeSpan.FromMinutes(5), 1));
        Put($"main/chat/{Today}.jsonl", Chat(A, "hello", TimeSpan.FromMinutes(2)) + Chat(B, "Hi there", TimeSpan.FromMinutes(1)) + "{\"at\":");   // The last half written
        Put($"retake/chat/{Today}.jsonl", Chat(C, "привет", TimeSpan.FromSeconds(30)));
        Put("main/maps.jsonl", Map("de_dust2", TimeSpan.FromHours(1), TimeSpan.FromMinutes(30), 5) + Map("de_mirage", TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(1), 8));

        using History history = Start();

        Assert.Equal(new[] { "A", "B", "C", "Hidden" }, history.All().Select(p => p.Name).Order());
        Assert.Equal(300, history.Player(A)?.Seconds);
        Assert.Equal(new[] { 3, 4 }, history.Counts("main", _time.GetUtcNow().AddHours(-1)).Select(x => x.Players));
        Assert.Equal(1, Assert.Single(history.Counts("_", _time.GetUtcNow().AddHours(-1))).Players);
        var (rows, total) = history.Chat(null, null, "", 1, 25);
        Assert.Equal(3, total);
        Assert.Equal(new[] { ("привет", "retake"), ("Hi there", "main"), ("hello", "main") }, rows.Select(l => (l.Text, l.Server)));
        Assert.Equal(new[] { "de_mirage", "de_dust2" }, history.RecentMaps("main", 10).Select(m => m.Map));
        Assert.Equal(8, history.RecentMaps("main", 1)[0].Peak);
        Assert.Contains(history.MapTotals(), m => m.Map == "de_mirage" && m.Plays == 1 && m.Seconds == 600);   // By its two counts
        Assert.Contains(history.MapTotals(), m => m.Map == "de_dust2" && m.Plays == 1 && m.Seconds == 0);     // No counts from then

        Assert.False(Directory.Exists(Old));
        Assert.False(Directory.Exists(Path.Combine(_dir, "imported")));
    }

    // Chat search by the folded copy: any case in any alphabet, names too; lines from before it (find '') by LIKE, then folded
    [Fact]
    public void ChatSearchFindsAnyCaseAndFoldsOlderLines()
    {
        using (History history = Start())
        {
            history.OnChat("main", new ChatMessage { SteamId = A, Name = "Łukasz", Text = "Привет всем" });
            history.OnChat("main", new ChatMessage { SteamId = B, Name = "Bob", Text = "100% sure" });
            Assert.Equal("Привет всем", Assert.Single(history.Chat(null, null, "ПРИВЕТ", 1, 25).Rows).Text);
            Assert.Single(history.Chat(null, null, "łukasz", 1, 25).Rows);
            Assert.Single(history.Chat(null, null, "0% s", 1, 25).Rows);   // % and _ are taken as typed
            Assert.Empty(history.Chat(null, null, "всем\nbob", 1, 25).Rows);
        }
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, "UPDATE history_chat SET find = ''"));   // As an upgraded panel has them

        using History again = Start();
        Assert.Single(again.Chat(null, null, "bob", 1, 25).Rows);   // By LIKE until folded
        again.RefoldChat();
        Assert.Equal(0L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM history_chat WHERE find = ''")));
        Assert.Single(again.Chat(null, null, "привет", 1, 25).Rows);
    }

    // An old backup restored puts the folder back: what it holds replaces that kind here (here players, chat and counts; it has
    // no map log, so the map log stays)
    [Fact]
    public void AnOldBackupsHistoryReplacesWhatIsHere()
    {
        using (History history = Start())
        {
            history.OnStatus("main", Status("de_dust2", A));
            history.OnStatus("main", Status("de_mirage", A));
            history.OnChat("main", new ChatMessage { SteamId = A, Name = "A", Text = "before" });
        }
        Put("players.json", JsonSerializer.Serialize(new[] { new History.PlayerRecord { SteamId = B, Name = "Restored" } }, Json));
        Put($"retake/chat/{Today}.jsonl", Chat(B, "restored", TimeSpan.FromMinutes(1)));
        Put($"retake/counts-{Month}.csv", Count(TimeSpan.FromMinutes(1), 7));
        Expect();

        using History again = Start();

        Assert.Null(again.Player(A));
        Assert.Equal("Restored", again.Player(B)?.Name);
        Assert.Equal("restored", Assert.Single(again.Chat(null, null, "", 1, 25).Rows).Text);
        Assert.Empty(again.Counts("main", _time.GetUtcNow().AddDays(-1)));
        Assert.Equal(7, Assert.Single(again.Counts("retake", _time.GetUtcNow().AddDays(-1))).Players);
        Assert.Equal(new[] { "de_mirage", "de_dust2" }, again.RecentMaps("main", 10).Select(m => m.Map));   // mirage ended as the panel stopped
        Assert.False(Directory.Exists(Old));
    }

    // As a restore says before the files go in (Backup)
    private void Expect()
    {
        using var connection = new PanelStore(_dir).Db.Open();
        PanelDb.Expect(connection, "history");
    }

    // Going back to a panel from before panel.db: it began empty and wrote a few players of its own. Updated again, the players
    // and the chat here stay, and its folder is kept aside whole
    [Fact]
    public void AnOlderPanelsHistoryIsKeptAside()
    {
        using (History history = Start())
        {
            history.OnStatus("main", Status("de_dust2", A));
            history.OnChat("main", new ChatMessage { SteamId = A, Name = "A", Text = "before" });
        }
        Put("players.json", JsonSerializer.Serialize(new[] { new History.PlayerRecord { SteamId = B, Name = "Meanwhile" } }, Json));
        Put($"main/chat/{Today}.jsonl", Chat(B, "meanwhile", TimeSpan.FromMinutes(1)));

        using History again = Start();

        Assert.NotNull(again.Player(A));
        Assert.Null(again.Player(B));
        Assert.Equal("before", Assert.Single(again.Chat(null, null, "", 1, 25).Rows).Text);
        Assert.False(Directory.Exists(Old));
        string kept = Assert.Single(new PanelStore(_dir).Db.NotImported());
        Assert.Contains("Meanwhile", File.ReadAllText(Path.Combine(kept, "history", "players.json")));
        Assert.True(File.Exists(Path.Combine(kept, "history", "main", "chat", $"{Today}.jsonl")));
    }

    // An empty folder (nothing an older panel wrote) isn't a history to put in: what's here stays
    [Fact]
    public void AnEmptyHistoryFolderChangesNothing()
    {
        using (History history = Start())
            history.OnChat("main", new ChatMessage { SteamId = A, Name = "A", Text = "kept" });
        Directory.CreateDirectory(Path.Combine(Old, "main", "chat"));

        using History again = Start();

        Assert.Equal("kept", Assert.Single(again.Chat(null, null, "", 1, 25).Rows).Text);
    }

    // players.json can't be read: it's set aside in data/history (Status lists it), the players start empty, and the chat and
    // counts still go in and their files go
    [Fact]
    public void UnreadablePlayersJsonIsSetAsideAndTheRestImports()
    {
        Put("players.json", "[{\"steamId\":");
        Put($"main/chat/{Today}.jsonl", Chat(A, "hello", TimeSpan.FromMinutes(1)));
        Put($"main/counts-{Month}.csv", Count(TimeSpan.FromMinutes(1), 2));
        using (History history = Start())
        {
            Assert.Empty(history.All());
            Assert.Equal(1, history.Chat(null, null, "", 1, 25).Total);
            Assert.Single(history.Counts("main", _time.GetUtcNow().AddHours(-1)));
        }
        var (file, kept) = Assert.Single(JsonFile.Unreadable(Old));
        Assert.Equal("players.json", file);
        Assert.Equal("[{\"steamId\":", File.ReadAllText(Path.Combine(Old, kept)));
        Assert.Equal(new[] { kept }, Directory.GetFileSystemEntries(Old).Select(Path.GetFileName));   // Nothing else left
    }

    // Only an unreadable players.json: nothing goes in, the players here stay; fixed and renamed back, it replaces the players
    // alone, and the chat since stays
    [Fact]
    public void AFixedPlayersJsonPutBackReplacesOnlyThePlayers()
    {
        using (History history = Start())
        {
            history.OnStatus("main", Status("de_dust2", A));
            history.OnChat("main", new ChatMessage { SteamId = A, Name = "A", Text = "since" });
        }
        Put("players.json", "[");
        Expect();
        using (History history = Start())
            Assert.Equal("P28", history.Player(A)?.Name);
        string kept = Assert.Single(JsonFile.Unreadable(Old)).Kept;

        File.Move(Path.Combine(Old, kept), Path.Combine(Old, "players.json"));
        File.WriteAllText(Path.Combine(Old, "players.json"), JsonSerializer.Serialize(new[] { new History.PlayerRecord { SteamId = B, Name = "Fixed" } }, Json));
        using History again = Start();

        Assert.Equal("Fixed", Assert.Single(again.All()).Name);
        Assert.Equal("since", Assert.Single(again.Chat(null, null, "", 1, 25).Rows).Text);
        Assert.False(Directory.Exists(Old));
    }

    [Fact]
    public void ChatPagesFiltersAndSearches()
    {
        using History history = Start();
        DateTimeOffset start = _time.GetUtcNow().AddHours(-1);
        // 30 lines a minute apart over two servers (even lines on main), every third from B, one in Cyrillic
        string Text(int i) => i == 25 ? "ПРИВЕТ всем" : $"line {i}";
        for (int i = 0; i < 30; i++)
            history.OnChat(i % 2 == 0 ? "main" : "retake", new ChatMessage { At = start.AddMinutes(i), SteamId = i % 3 == 0 ? B : A, Name = i % 3 == 0 ? "Bravo" : "Alpha", Text = Text(i) });

        // Newest first, a page at a time
        var (first, total) = history.Chat(null, null, "", 1, 10);
        Assert.Equal(30, total);
        Assert.Equal(Enumerable.Range(20, 10).Reverse().Select(Text), first.Select(l => l.Text));
        Assert.Equal(Enumerable.Range(0, 10).Reverse().Select(Text), history.Chat(null, null, "", 3, 10).Rows.Select(l => l.Text));
        Assert.Empty(history.Chat(null, null, "", 4, 10).Rows);
        // Servers read one by one and merged give the same pages
        Assert.Equal(first, history.Chat(null, null, "", 1, 10, allow: _ => true).Rows);
        Assert.Equal(history.Chat(null, null, "", 2, 10).Rows, history.Chat(null, null, "", 2, 10, allow: _ => true).Rows);

        Assert.Equal(15, history.Chat("main", null, "", 1, 10).Total);
        Assert.Equal(15, history.Chat("MAIN", null, "", 1, 10).Total);   // Server names in any case, as their folders were
        Assert.Equal(10, history.Chat(null, B, "", 1, 25).Total);
        Assert.Equal(new[] { 24, 18, 12, 6, 0 }.Select(Text), history.Chat("main", B, "", 1, 25).Rows.Select(l => l.Text));
        Assert.Equal("ПРИВЕТ всем", Assert.Single(history.Chat(null, null, "привет", 1, 25).Rows).Text);   // Any case, any alphabet
        Assert.Equal(10, history.Chat(null, null, "BRAVO", 1, 25).Total);   // Names too
        Assert.Equal(10, history.Chat(null, null, B, 1, 25).Total);         // And a SteamID typed in the search
        Assert.Equal(11, history.Chat(null, null, "line 1", 1, 25).Total);  // 1, and 10 to 19
        Assert.Equal(10, history.Chat(null, null, "", 1, 25, since: start.AddMinutes(20)).Total);
        // Only the servers the viewer may see
        var retake = history.Chat(null, null, "", 1, 25, allow: s => s == "retake");
        Assert.Equal(15, retake.Total);
        Assert.All(retake.Rows, l => Assert.Equal("retake", l.Server));
        Assert.Equal(0, history.Chat("main", null, "", 1, 25, allow: s => s == "retake").Total);
        Assert.Equal(0, history.Chat(null, null, "", 1, 25, allow: _ => false).Total);
    }

    // Moderate's chat log by Keyset: newest first over every server, lines written in the same millisecond (on one server or
    // two) kept in order, nothing skipped or twice either way, and a search, a SteamID and the servers allowed kept
    [Fact]
    public void ChatPagesGoOnFromALine()
    {
        using History history = Start();
        DateTimeOffset start = _time.GetUtcNow().AddHours(-1);
        // 23 lines, three at a time in one millisecond, over two servers
        for (int i = 0; i < 23; i++)
            history.OnChat(i % 2 == 0 ? "main" : "retake", new ChatMessage { At = start.AddMinutes(i / 3), SteamId = i % 3 == 0 ? B : A, Name = "N", Text = $"line {i}" });
        List<string> Walk(Func<Keyset?, KeysetPage<History.ChatLine>> page, out int pages)
        {
            var seen = new List<string>();
            pages = 0;
            Keyset? older = null;
            do
            {
                KeysetPage<History.ChatLine> one = page(older);
                Assert.Equal(older == null, one.First);
                seen.AddRange(one.Rows.Select(l => l.Text));
                older = one.Older;
                pages++;
            }
            while (older != null);
            return seen;
        }

        // The same lines and order as the page-numbered read, on every server and on those allowed
        List<string> all = history.Chat(null, null, "", 1, 100).Rows.Select(l => l.Text).ToList();
        Assert.Equal(23, all.Count);
        Assert.Equal(all, Walk(from => history.ChatPage(null, "", 4, older: from).Page, out int pages));
        Assert.Equal(6, pages);
        Assert.Equal(all, Walk(from => history.ChatPage(null, "", 4, allow: _ => true, older: from).Page, out _));
        Assert.Equal(all.Where(t => int.Parse(t[5..]) % 2 == 1), Walk(from => history.ChatPage(null, "", 5, allow: s => s == "retake", older: from).Page, out _));
        Assert.Equal(all.Where(t => int.Parse(t[5..]) % 3 == 0), Walk(from => history.ChatPage(B, "", 2, older: from).Page, out _));
        Assert.Equal(new[] { "line 22", "line 21", "line 20", "line 2" }, Walk(from => history.ChatPage(null, "line 2", 3, older: from).Page, out _));

        // Back through Newer gives each page again, and the first page whole
        var forward = new List<KeysetPage<History.ChatLine>> { history.ChatPage(null, "", 4, allow: _ => true).Page };
        while (forward[^1].Older is { } older)
            forward.Add(history.ChatPage(null, "", 4, allow: _ => true, older: older).Page);
        for (int i = forward.Count - 1; i > 0; i--)
        {
            KeysetPage<History.ChatLine> back = history.ChatPage(null, "", 4, allow: _ => true, newer: forward[i].Newer).Page;
            Assert.Equal(forward[i - 1].Rows, back.Rows);
            Assert.Equal(i == 1, back.First);
        }
        Assert.Equal(23, history.ChatPage(null, "", 4, older: forward[2].Older).Total);   // The count is the whole list's
        foreach (int size in new[] { 3, 4, 10 })   // More than a page, just one, less than one
            Assert.Equal(4, history.ChatPage(null, "line 2", size).Total);
    }

    // Anyone may search the boards: a former name finds nobody there. Staff, whose list shows the names, do find them by it
    [Fact]
    public void OnlyStaffFindAPlayerByAFormerName()
    {
        Put("players.json", JsonSerializer.Serialize(new[] { new History.PlayerRecord { SteamId = A, Name = "Newname", Names = new() { "Newname", "Oldname" }, LastSeen = _time.GetUtcNow(), Seconds = 600 } }, Json));
        using History history = Start();
        foreach (string board in new[] { "played", "newest" })
        {
            Assert.Equal(0, history.BoardPage(board, "oldname", 1, 25, _ => false)!.Value.Total);
            Assert.Equal(1, history.BoardPage(board, "newname", 1, 25, _ => false)!.Value.Total);
            Assert.Equal(1, history.BoardPage(board, A, 1, 25, _ => false)!.Value.Total);
        }
        Assert.Equal(1, history.Players("oldname", 1, 25).Total);
    }

    // Chat and counts go by when they were written, players by when they were last seen; from memory and the database alike
    [Fact]
    public void PruneKeepsWhatTheRetentionSays()
    {
        File.WriteAllText(Path.Combine(_dir, "panel.json"), """{"retention":{"chatDays":7,"countDays":30,"playerDays":60}}""");
        DateTimeOffset now = _time.GetUtcNow();
        Put("players.json", JsonSerializer.Serialize(new[]
        {
            new History.PlayerRecord { SteamId = A, Name = "Recent", LastSeen = now.AddDays(-59) },
            new History.PlayerRecord { SteamId = B, Name = "Gone", LastSeen = now.AddDays(-61) }
        }, Json));
        Put($"main/counts-{Month}.csv", Count(TimeSpan.FromDays(31), 1) + Count(TimeSpan.FromDays(29), 2));
        Put($"main/chat/{Today}.jsonl", Chat(A, "old", TimeSpan.FromDays(8)) + Chat(A, "new", TimeSpan.FromDays(6)));
        using (History history = Start())
        {
            history.Prune();
            Assert.Equal("new", Assert.Single(history.Chat(null, null, "", 1, 25).Rows).Text);
            Assert.Equal(2, Assert.Single(history.Counts("main", now.AddDays(-400))).Players);
            Assert.Equal("Recent", Assert.Single(history.All()).Name);
        }
        using History again = Start();
        Assert.Null(again.Player(B));
        Assert.NotNull(again.Player(A));
    }

    // Agents write chat, counts and maps while pages read them: nothing fails, and every line is there at the end
    [Fact]
    public async Task ReadsWhileItWrites()
    {
        using History history = Start();
        const int Lines = 400, Maps = 450;   // Enough map changes for the map log to be trimmed while it's read
        var writers = new[]
        {
            Task.Run(() =>
            {
                for (int i = 0; i < Lines; i++)
                    history.OnChat(i % 2 == 0 ? "main" : "retake", new ChatMessage { SteamId = A, Name = "A", Text = $"line {i}" });
            }),
            Task.Run(() =>
            {
                for (int i = 0; i < Maps; i++)
                    history.OnStatus("main", Status(i % 2 == 0 ? "de_dust2" : "de_mirage", A, B));
            })
        };
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!writers.All(w => w.IsCompleted))
            {
                history.Chat(null, null, "", 1, 25);
                history.Chat("main", A, "line", 1, 25);
                history.Chat(null, null, "", 1, 25, allow: _ => true);
                history.Counts("main", _time.GetUtcNow().AddDays(-1));
                history.RecentMaps("main", 10);
                history.MapTotals();
                history.Board(false, _ => false);
                history.Save();
            }
        })).ToArray();
        await Task.WhenAll(writers.Concat(readers));

        Assert.Equal(Lines, history.Chat(null, null, "", 1, 25).Total);
        Assert.Equal(401, history.RecentMaps("main", 1000).Count);   // 449 ended, the newest 400 kept, and the one playing now
    }
}

// The panel stopping (an update, a restart): the time played until then counts, and the map playing then is written
public sealed class HistoryStopTests : IDisposable
{
    private const string A = "76561197960265728", B = "76561197960265729";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;
    private readonly FakeTime _time = new();

    public HistoryStopTests()
    {
        _store = new PanelStore(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), "{}");
    }

    public void Dispose() => TestFolder.Delete(_dir);

    private static StatusSnapshot Status(string map, params string[] players) => new()
    {
        Players = players.Length, MaxPlayers = 10, Map = new NamedItem { Name = map },
        Roster = players.Select(id => new RosterEntry { SteamId = id, Name = "P" + id[^2..] }).ToList()
    };

    [Fact]
    public void StoppingEndsTheSessionsAndTheMapRunningThen()
    {
        var lifetime = new Microsoft.Extensions.Hosting.Internal.ApplicationLifetime(NullLogger<Microsoft.Extensions.Hosting.Internal.ApplicationLifetime>.Instance);
        var history = new History(_store, NullLogger<History>.Instance, lifetime, _time);
        history.OnStatus("Surf", Status("de_dust2", A, B));
        _time.Advance(TimeSpan.FromMilliseconds(1100));

        lifetime.StopApplication();   // As the host begins to stop: before the links close
        Assert.Empty(history.OnlineOn("Surf"));
        history.OnStatus("Surf", Status("de_dust2", A));   // A status in the last moments starts nothing again
        Assert.Empty(history.OnlineOn("Surf"));
        history.Dispose();   // Once only

        using var again = new History(_store, NullLogger<History>.Instance, null, _time);
        History.PlayerRecord a = again.Player(A)!;
        Assert.True(a.Seconds >= 1);
        Assert.Equal(1, a.Sessions);
        Assert.Equal(a.Seconds, a.ServerSeconds["Surf"]);
        History.MapPlay map = Assert.Single(again.RecentMaps("Surf", 10));
        Assert.Equal(("de_dust2", 2), (map.Map, map.Peak));
        Assert.NotNull(map.End);
    }

    // Without the host (the command line, a test): Dispose does the same
    [Fact]
    public void DisposingEndsThemToo()
    {
        var history = new History(_store, NullLogger<History>.Instance, null, _time);
        history.OnStatus("Surf", Status("de_mirage", A));
        _time.Advance(TimeSpan.FromMilliseconds(1100));
        history.Dispose();

        using var again = new History(_store, NullLogger<History>.Instance, null, _time);
        Assert.True(again.Player(A)!.Seconds >= 1);
        Assert.NotNull(Assert.Single(again.RecentMaps("Surf", 10)).End);
    }
}
