using System.Text.Json;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// History: places on the play-time boards (worked out once a minute, not per profile view), players.json saved from a
// snapshot, and its files read while they're written
public sealed class HistoryTests : IDisposable
{
    private const string A = "76561197960265728", B = "76561197960265729", C = "76561197960265730", Hidden = "76561197960265731";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;

    public HistoryTests()
    {
        _store = new PanelStore(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), "{}");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private History Start() => new(_store, NullLogger<History>.Instance);

    // Players as players.json had them: all-time seconds, and this week's (C's are from another week, so they don't count)
    private void Players()
    {
        string week = History.WeekOf(DateTimeOffset.UtcNow);
        var players = new[]
        {
            new History.PlayerRecord { SteamId = A, Name = "A", Seconds = 300, Week = week, WeekSeconds = 100 },
            new History.PlayerRecord { SteamId = B, Name = "B", Seconds = 200, Week = week, WeekSeconds = 300 },
            new History.PlayerRecord { SteamId = C, Name = "C", Seconds = 100, Week = "2000-W01", WeekSeconds = 999 },
            new History.PlayerRecord { SteamId = Hidden, Name = "Hidden", Seconds = 250, Week = week, WeekSeconds = 250 }
        };
        Directory.CreateDirectory(Path.Combine(_dir, "history"));
        File.WriteAllText(Path.Combine(_dir, "history", "players.json"), JsonSerializer.Serialize(players, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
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

    [Fact]
    public void SaveWritesPlayersJson()
    {
        using (History history = Start())
        {
            history.OnStatus("main", Status("de_dust2", A));
            history.Save();
            Assert.True(File.Exists(Path.Combine(_dir, "history", "players.json")));
            Assert.False(File.Exists(Path.Combine(_dir, "history", "players.json.tmp")));
        }
        using History again = Start();
        Assert.Equal("P28", again.Player(A)?.Name);
    }

    [Fact]
    public void UnreadablePlayersJsonIsSetAside()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "history"));
        File.WriteAllText(Path.Combine(_dir, "history", "players.json"), "[{\"steamId\":");
        using (History history = Start())
        {
            Assert.Empty(history.All());
            history.OnStatus("main", Status("de_dust2", A));
        }   // Saves a new players.json
        var (file, kept) = Assert.Single(JsonFile.Unreadable(Path.Combine(_dir, "history")));
        Assert.Equal("players.json", file);
        Assert.Equal("[{\"steamId\":", File.ReadAllText(Path.Combine(_dir, "history", kept)));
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
                history.Counts("main", DateTimeOffset.UtcNow.AddDays(-1));
                history.RecentMaps("main", 10);
                history.MapTotals();
                history.Board(false, _ => false);
            }
        })).ToArray();
        await Task.WhenAll(writers.Concat(readers));

        Assert.Equal(Lines, history.Chat(null, null, "", 1, 25).Total);
        Assert.InRange(history.RecentMaps("main", 1000).Count, 2, 401);   // Trimmed to the newest 200 past 400, while being read
    }
}
