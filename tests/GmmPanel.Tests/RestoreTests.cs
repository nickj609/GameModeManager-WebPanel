using System.IO.Compression;
using System.Text;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// A backup restore: checked when it's uploaded and put in at the next start (Backup.ApplyPending), so the running panel
// can't save what it holds back over it. Backup.LastRestore is shared, so every test of it stays in this class (one at a time)
public sealed class RestoreTests : IDisposable
{
    private const string OldPanel = "{\"note\":\"old\"}", NewPanel = "{\"note\":\"new\"}";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;
    private readonly Backup _backup;

    public RestoreTests()
    {
        _store = new PanelStore(_dir);
        _backup = new Backup(_store);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static MemoryStream Zip(params (string Name, string Text)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        stream.Position = 0;
        return stream;
    }

    private void Put(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Read(string name) => File.ReadAllText(Path.Combine(_dir, name));

    // The next start
    private void Start() => new Backup(_store).ApplyPending(NullLogger.Instance);

    [Fact]
    public async Task UploadWaitsForTheNextStart()
    {
        Put("tickets.json", "old");
        var (problem, files) = await _backup.StageAsync(Zip(("panel.json", "{}"), ("tickets.json", "new")));
        Assert.Null(problem);
        Assert.Equal(2, files);
        Assert.True(_backup.Pending);
        Assert.Equal("old", Read("tickets.json"));
        Assert.False(File.Exists(Path.Combine(_dir, "restore-pending.zip.tmp")));
    }

    [Theory]
    [InlineData("../panel.json")]
    [InlineData("history/../../escape.json")]
    [InlineData("keys/key.xml")]
    public async Task RefusesWhatABackupDoesNotHold(string name)
    {
        var (problem, _) = await _backup.StageAsync(Zip(("panel.json", "{}"), (name, "x")));
        Assert.NotNull(problem);
        Assert.Contains(name, problem);
        Assert.False(_backup.Pending);
    }

    [Fact]
    public async Task RefusesAZipWithoutPanelJson()
    {
        var (problem, _) = await _backup.StageAsync(Zip(("tickets.json", "[]")));
        Assert.Equal("The backup has no panel.json: it isn't a panel backup.", problem);
        Assert.False(_backup.Pending);
    }

    // The panel wouldn't start on it after the restart
    [Theory]
    [InlineData("{\"admins\": [")]
    [InlineData("null")]
    public async Task RefusesAPanelJsonThePanelCannotRead(string panel)
    {
        var (problem, _) = await _backup.StageAsync(Zip(("panel.json", panel)));
        Assert.Equal("The backup's panel.json can't be read.", problem);
        Assert.False(_backup.Pending);
    }

    [Fact]
    public async Task RefusesWhatIsNotAZip()
    {
        var (problem, _) = await _backup.StageAsync(new MemoryStream(Encoding.UTF8.GetBytes("not a zip")));
        Assert.Equal("That isn't a zip file.", problem);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task CancelDropsTheWaitingRestore()
    {
        await _backup.StageAsync(Zip(("panel.json", "{}")));
        Assert.True(_backup.Cancel());
        Assert.False(_backup.Pending);
        Assert.False(_backup.Cancel());
    }

    [Fact]
    public async Task StartPutsItInAndKeepsWhatWasThere()
    {
        Put("panel.json", OldPanel);
        Put("tickets.json", "old tickets");
        Put("history/players.json", "old players");
        await _backup.StageAsync(Zip(("panel.json", NewPanel), ("tickets.json", "new tickets"), ("history/players.json", "new players"),
            ("maps/logo.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><script>alert(1)</script><rect width=\"10\" height=\"10\"/></svg>"),
            ("maps/broken.svg", "not a drawing")));
        Start();

        Assert.Equal(NewPanel, Read("panel.json"));
        Assert.Equal("new tickets", Read("tickets.json"));
        Assert.Equal("new players", Read("history/players.json"));
        // An SVG is cleaned as an uploaded one is; one that isn't a drawing is left out
        Assert.DoesNotContain("script", Read("maps/logo.svg"));
        Assert.Contains("<rect", Read("maps/logo.svg"));
        Assert.False(File.Exists(Path.Combine(_dir, "maps", "broken.svg")));
        Assert.Equal(4, Backup.LastRestore?.Files);
        Assert.Null(Backup.LastRestore?.Problem);
        Assert.False(_backup.Pending);

        // What was there before, in before-restore-<time>.zip; nothing else left behind
        using (ZipArchive before = ZipFile.OpenRead(Assert.Single(Directory.GetFiles(_dir, "before-restore-*.zip"))))
        using (var reader = new StreamReader(before.GetEntry("tickets.json")!.Open()))
            Assert.Equal("old tickets", reader.ReadToEnd());
        Assert.Empty(Directory.GetFiles(_dir, "*.restoring", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_dir, "*.old", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_dir, "restore-*.zip"));
    }

    // What this fixes: History saved the players it held over a restore (every 2 minutes, and when the panel stopped)
    [Fact]
    public async Task RunningPanelCannotUndoARestore()
    {
        Put("panel.json", "{}");
        using (var history = new History(_store, NullLogger<History>.Instance))
        {
            history.OnStatus("main", new StatusSnapshot
            {
                Players = 1, MaxPlayers = 10, Map = new NamedItem { Name = "de_dust2" },
                Roster = new() { new RosterEntry { SteamId = "76561197960265728", Name = "Before" } }
            });
            var (problem, _) = await _backup.StageAsync(Zip(("panel.json", "{}"),
                ("history/players.json", "[{\"steamId\":\"76561197960265729\",\"name\":\"Restored\"}]")));
            Assert.Null(problem);
        }   // The panel stopping: History saves what it holds
        Start();

        using var again = new History(_store, NullLogger<History>.Instance);
        Assert.Equal("Restored", again.Player("76561197960265729")?.Name);
        Assert.Null(again.Player("76561197960265728"));
    }

    [Fact]
    public void UnreadableWaitingZipChangesNothing()
    {
        Put("tickets.json", "old tickets");
        Put("restore-pending.zip", "not a zip");
        Start();

        Assert.Equal("old tickets", Read("tickets.json"));
        Assert.False(_backup.Pending);
        Assert.NotNull(Backup.LastRestore?.Problem);
        Assert.Equal(Backup.LastRestore?.Kept, Path.GetFileName(Assert.Single(Directory.GetFiles(_dir, "restore-failed-*.zip"))));
        Assert.Empty(Directory.GetFiles(_dir, "before-restore-*.zip"));
    }

    // A file that can't go in (here a folder holds its name) puts back the ones already in: all restored, or none
    [Fact]
    public async Task FailureHalfWayPutsEverythingBack()
    {
        Put("panel.json", OldPanel);
        Put("tickets.json", "old tickets");
        Directory.CreateDirectory(Path.Combine(_dir, "users.json"));
        await _backup.StageAsync(Zip(("panel.json", NewPanel), ("tickets.json", "new tickets"), ("users.json", "new users")));
        Start();

        Assert.Equal(OldPanel, Read("panel.json"));
        Assert.Equal("old tickets", Read("tickets.json"));
        Assert.True(Directory.Exists(Path.Combine(_dir, "users.json")));
        Assert.NotNull(Backup.LastRestore?.Problem);
        Assert.Equal(0, Backup.LastRestore?.Files);
        Assert.Single(Directory.GetFiles(_dir, "restore-failed-*.zip"));
        Assert.Empty(Directory.GetFiles(_dir, "*.restoring", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_dir, "*.old", SearchOption.AllDirectories));
        Assert.False(_backup.Pending);
    }
}
