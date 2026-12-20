using System.IO.Compression;
using System.Text;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// A backup and its restore: checked when it's uploaded and put in at the next start (Backup.ApplyPending), so the running
// panel can't save what it holds back over it. A backup holds panel.db; one from before it (tickets.json, history/ ...) still
// restores, its files read in by the stores at the next start. Backup.LastRestore is shared, so every test of it stays in
// this class (one at a time). The database tests use a store of their own ("things"), or stand-ins named as the real ones'
// tables are, so they don't depend on how each store keeps its rows
public sealed class RestoreTests : IDisposable
{
    private const string OldPanel = "{\"note\":\"old\"}", NewPanel = "{\"note\":\"new\"}";
    private const string Unreadable = "The backup's panel.db can't be read.";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly PanelStore _store;
    private readonly Backup _backup;

    public RestoreTests()
    {
        _store = new PanelStore(_dir);
        _backup = new Backup(_store);
    }

    public void Dispose() => TestFolder.Delete(_dir);

    private static MemoryStream Zip(params (string Name, string Text)[] files) =>
        ZipBytes(files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Text))).ToArray());

    private static MemoryStream ZipBytes(params (string Name, byte[] Data)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in files)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(data);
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

    // "Download backup"
    private MemoryStream Download(bool history = true)
    {
        var stream = new MemoryStream();
        _backup.Write(stream, history, media: true, secrets: false);
        stream.Position = 0;
        return stream;
    }

    // A store's table, with these rows (the store made at its version when it isn't yet): here, or in another panel's database
    private void Rows(string store, string table, params string[] ids) => Rows(_store.Db, store, table, ids);

    private static void Rows(PanelDb db, string store, string table, params string[] ids)
    {
        db.Ensure(store, $"CREATE TABLE {table} (id TEXT PRIMARY KEY)", $"CREATE INDEX {table}_id ON {table} (id)");
        db.Write((c, t) =>
        {
            PanelDb.Execute(c, t, $"DELETE FROM {table}");
            foreach (string id in ids)
                PanelDb.Execute(c, t, $"INSERT INTO {table} (id) VALUES (@id)", ("@id", id));
        });
    }

    private string Here(string table) => _store.Db.Read(c => PanelDb.Scalar<string>(c, null, $"SELECT group_concat(id) FROM (SELECT id FROM {table} ORDER BY id)")) ?? "";

    // Another panel's database (made in the test's folder), as a backup's panel.db
    private byte[] OtherPanel(Action<PanelDb> make)
    {
        string dir = Path.Combine(_dir, "other-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var db = new PanelDb(dir);
        make(db);
        db.CopyTo(Path.Combine(dir, "copy.db"));
        return File.ReadAllBytes(Path.Combine(dir, "copy.db"));
    }

    // A zip's file, unpacked in the test's folder
    private string Unzip(Stream zip, string name)
    {
        string file = Path.Combine(_dir, "unzipped", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        archive.GetEntry(name)!.ExtractToFile(file);
        return file;
    }

    private static T? InFile<T>(string file, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        connection.Open();
        return PanelDb.Scalar<T>(connection, null, sql);
    }

    private void NothingLeftBehind()
    {
        Assert.Empty(Directory.GetFiles(_dir, "*.restoring*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_dir, "*.old", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_dir, "panel.db.backup-*"));
        Assert.Empty(Directory.GetFiles(_dir, "restore-check-*"));
    }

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
    [InlineData("panel.db-wal")]
    [InlineData("panel.db-shm")]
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
        Assert.Equal("The backup has no panel.json. It isn't a panel backup.", problem);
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

    // A backup from before panel.db: its files go back in the data folder, and each store reads its own in at the next start
    [Fact]
    public async Task AnOldBackupStillRestores()
    {
        Put("panel.json", OldPanel);
        Rows("things", "things", "here");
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
        // It has no panel.db, so the one here stays
        Assert.Equal("here", Here("things"));

        // What was there before, in before-restore-<time>.zip (the database too); nothing else left behind
        using (FileStream before = File.OpenRead(Assert.Single(Directory.GetFiles(_dir, "before-restore-*.zip"))))
        {
            using (var zip = new ZipArchive(before, ZipArchiveMode.Read, leaveOpen: true))
            using (var reader = new StreamReader(zip.GetEntry("panel.json")!.Open()))
                Assert.Equal(OldPanel, reader.ReadToEnd());
            Assert.Equal("here", InFile<string>(Unzip(before, "panel.db"), "SELECT id FROM things"));
        }
        NothingLeftBehind();
        Assert.Empty(Directory.GetFiles(_dir, "restore-*.zip"));
    }

    // What this fixes: History saved the players it held over a restore (every 2 minutes, and when the panel stopped). Through
    // History's own methods, so it holds however History keeps them; an old backup's history/ is read in at the next start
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

    // A file that can't go in (here a folder holds its name) puts back the ones already in, the database too: all restored,
    // or none
    [Fact]
    public async Task FailureHalfWayPutsEverythingBack()
    {
        Put("panel.json", OldPanel);
        Put("tickets.json", "old tickets");
        Rows("things", "things", "here");
        byte[] database = File.ReadAllBytes(Unzip(Download(), "panel.db"));
        Rows("things", "things", "later");
        Directory.CreateDirectory(Path.Combine(_dir, "users.json"));
        await _backup.StageAsync(ZipBytes(("panel.json", Encoding.UTF8.GetBytes(NewPanel)), ("panel.db", database),
            ("tickets.json", Encoding.UTF8.GetBytes("new tickets")), ("users.json", Encoding.UTF8.GetBytes("new users"))));
        Start();

        Assert.Equal(OldPanel, Read("panel.json"));
        Assert.Equal("old tickets", Read("tickets.json"));
        Assert.Equal("later", Here("things"));
        Assert.True(Directory.Exists(Path.Combine(_dir, "users.json")));
        Assert.NotNull(Backup.LastRestore?.Problem);
        Assert.Equal(0, Backup.LastRestore?.Files);
        Assert.Single(Directory.GetFiles(_dir, "restore-failed-*.zip"));
        NothingLeftBehind();
        Assert.False(_backup.Pending);
    }

    // SQLite's online copy, as one file: never panel.db-wal (where the last changes may still be) or -shm. An old file its
    // store hasn't imported yet goes in as it is
    [Fact]
    public void BackupHoldsTheDatabaseAsOneFile()
    {
        Put("panel.json", "{}");
        Put("tickets.json", "[]");
        Rows("things", "things", "a", "b");
        Assert.True(File.Exists(Path.Combine(_dir, "panel.db-wal")));   // Open, as while the panel runs

        MemoryStream backup = Download();
        using (var zip = new ZipArchive(backup, ZipArchiveMode.Read, leaveOpen: true))
            Assert.Equal(new[] { "panel.db", "panel.json", "tickets.json" }, zip.Entries.Select(e => e.FullName).Order());
        string copy = Unzip(backup, "panel.db");
        Assert.Equal("ok", InFile<string>(copy, "PRAGMA integrity_check"));
        Assert.Equal(2L, InFile<long>(copy, "SELECT COUNT(*) FROM things"));
        Assert.Equal("delete", InFile<string>(copy, "PRAGMA journal_mode"));
        NothingLeftBehind();
    }

    // History unticked: the copy has no history tables (nor its row in schema); the database here keeps all of it
    [Fact]
    public void HistoryLeftOutIsLeftOutOfTheCopyOnly()
    {
        Put("panel.json", "{}");
        Rows("things", "things", "a");
        Rows("history", "history_players", "p1");

        string copy = Unzip(Download(history: false), "panel.db");
        Assert.Equal(0L, InFile<long>(copy, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE 'history%'"));
        Assert.Equal(0L, InFile<long>(copy, "SELECT COUNT(*) FROM schema WHERE store = 'history'"));
        Assert.Equal(1L, InFile<long>(copy, "SELECT COUNT(*) FROM things"));
        Assert.Equal("p1", Here("history_players"));

        Assert.Equal("p1", InFile<string>(Unzip(Download(history: true), "panel.db"), "SELECT id FROM history_players"));
    }

    [Fact]
    public async Task RestoringABackupReplacesTheDatabase()
    {
        Put("panel.json", OldPanel);
        Rows("things", "things", "backed-up");
        MemoryStream backup = Download();
        Rows("things", "things", "later");

        var (problem, files) = await _backup.StageAsync(backup);
        Assert.Null(problem);
        Assert.Equal(2, files);
        Start();

        Assert.Null(Backup.LastRestore?.Problem);
        Assert.Equal("backed-up", Here("things"));
        Assert.Equal("wal", _store.Db.Read(c => PanelDb.Scalar<string>(c, null, "PRAGMA journal_mode")));
        using (FileStream before = File.OpenRead(Assert.Single(Directory.GetFiles(_dir, "before-restore-*.zip"))))
            Assert.Equal("later", InFile<string>(Unzip(before, "panel.db"), "SELECT id FROM things"));
        NothingLeftBehind();
        Assert.Empty(Directory.GetFiles(_dir, "restore-*.zip"));
    }

    // A sign-in's id works as a password for its browser: never in a backup, whatever is ticked, and a restore keeps the ones
    // here, so it signs nobody out and brings back none that was ended. Not even from a zip whose panel.db has some
    [Fact]
    public async Task SignInsStayOutOfBackupsAndRestores()
    {
        Put("panel.json", "{}");
        Rows("things", "things", "a");
        Rows("sessions", "sessions", "ended", "still-on");
        foreach (bool history in new[] { true, false })
        {
            string copy = Unzip(Download(history), "panel.db");
            Assert.Equal(0L, InFile<long>(copy, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE 'sessions%'"));
            Assert.Equal(0L, InFile<long>(copy, "SELECT COUNT(*) FROM schema WHERE store = 'sessions'"));
        }

        // Since: one signed out, one signed in
        Rows("sessions", "sessions", "still-on", "new");
        byte[] theirs = OtherPanel(db =>
        {
            Rows(db, "things", "things", "restored");
            Rows(db, "sessions", "sessions", "ended", "theirs");
        });
        await _backup.StageAsync(ZipBytes(("panel.json", Encoding.UTF8.GetBytes("{}")), ("panel.db", theirs)));
        Start();

        Assert.Null(Backup.LastRestore?.Problem);
        Assert.Equal("restored", Here("things"));
        Assert.Equal("new,still-on", Here("sessions"));
        Assert.Equal(2L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT version FROM schema WHERE store = 'sessions'")));
    }

    // As a backup from before panel.db left out a history/ it didn't have: the history here, with its version and indexes
    [Fact]
    public async Task RestoreWithoutHistoryKeepsTheHistoryHere()
    {
        Put("panel.json", "{}");
        Rows("things", "things", "a");
        Rows("history", "history_players", "p1");
        MemoryStream backup = Download(history: false);
        Rows("things", "things", "b");
        Rows("history", "history_players", "p1", "p2");

        await _backup.StageAsync(backup);
        Start();

        Assert.Null(Backup.LastRestore?.Problem);
        Assert.Equal("a", Here("things"));
        Assert.Equal("p1,p2", Here("history_players"));
        Assert.Equal(2L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT version FROM schema WHERE store = 'history'")));
        Assert.Equal(1L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'history_players_id'")));
    }

    [Fact]
    public async Task RefusesADatabaseSQLiteCannotRead()
    {
        var (problem, _) = await _backup.StageAsync(Zip(("panel.json", "{}"), ("panel.db", "not a database")));
        Assert.Equal(Unreadable, problem);

        // A real one, damaged: its second page (a table's) overwritten
        Put("panel.json", "{}");
        Rows("things", "things", "a");
        byte[] database = File.ReadAllBytes(Unzip(Download(), "panel.db"));
        Array.Fill(database, (byte)0xFF, 4096, 64);
        (problem, _) = await _backup.StageAsync(ZipBytes(("panel.json", Encoding.UTF8.GetBytes("{}")), ("panel.db", database)));
        Assert.Equal(Unreadable, problem);
        Assert.False(_backup.Pending);
        NothingLeftBehind();
    }

    // Checked again when it goes in (a zip put there by hand isn't checked at upload)
    [Fact]
    public void DamagedDatabaseWaitingChangesNothing()
    {
        Put("panel.json", OldPanel);
        Rows("things", "things", "here");
        using (FileStream pending = File.Create(Path.Combine(_dir, "restore-pending.zip")))
            Zip(("panel.json", NewPanel), ("panel.db", "not a database")).CopyTo(pending);
        Start();

        Assert.Equal(Unreadable, Backup.LastRestore?.Problem);
        Assert.Equal(OldPanel, Read("panel.json"));
        Assert.Equal("here", Here("things"));
        Assert.Single(Directory.GetFiles(_dir, "restore-failed-*.zip"));
        NothingLeftBehind();
    }

    // The panel wouldn't start on a store newer than it knows (PanelDb.Ensure)
    [Fact]
    public async Task RefusesADatabaseFromANewerPanel()
    {
        Put("panel.json", "{}");
        byte[] newer = OtherPanel(db => db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)", "CREATE INDEX things_id ON things (id)"));
        _store.Db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");

        var (problem, _) = await _backup.StageAsync(ZipBytes(("panel.json", Encoding.UTF8.GetBytes("{}")), ("panel.db", newer)));
        Assert.Equal("The backup is from a newer panel. Update this panel first.", problem);
        Assert.False(_backup.Pending);
    }
}
