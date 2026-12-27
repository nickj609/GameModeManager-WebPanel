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
        Assert.Empty(Directory.GetFiles(_dir, "*.replaced", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_dir, "panel.db.backup-*"));
        Assert.Empty(Directory.GetFiles(_dir, "restore-check-*"));
        Assert.Empty(Directory.GetFiles(_dir, "restore-underway.json*"));
    }

    // The panel stopped (a power cut, a killed container) after each thing a restore does, and started again on the folder as
    // it was then: everything the backup held is in, or nothing of it, and the owner is told which
    [Fact]
    public async Task StoppedAnywhereItIsAllRestoredOrAsItWas()
    {
        Put("panel.json", OldPanel);
        Put("branding/logo.png", "old logo");
        Rows("things", "things", "backed-up");
        byte[] database = File.ReadAllBytes(Unzip(Download(), "panel.db"));
        Rows("things", "things", "later");
        PanelDb.Release(_dir);
        await _backup.StageAsync(ZipBytes(("panel.json", Encoding.UTF8.GetBytes(NewPanel)), ("panel.db", database),
            ("branding/logo.png", Encoding.UTF8.GetBytes("new logo")), ("maps/de_dust2.webp", Encoding.UTF8.GetBytes("new map"))));

        string cuts = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var stopped = new List<string>();
            new Backup(_store)
            {
                Did = () =>
                {
                    string cut = Path.Combine(cuts, stopped.Count.ToString("00"));
                    stopped.Add(cut);
                    foreach (string file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories).Where(f => !f.Contains("unzipped")))
                    {
                        string copy = Path.Combine(cut, Path.GetRelativePath(_dir, file));
                        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                        File.Copy(file, copy);
                    }
                }
            }.ApplyPending(NullLogger.Instance);
            Assert.True(stopped.Count > 15, $"only {stopped.Count} steps");

            int undone = 0, done = 0;
            foreach (string cut in stopped)
            {
                bool waiting = File.Exists(Path.Combine(cut, "restore-pending.zip"));
                var store = new PanelStore(cut);
                new Backup(store).ApplyPending(NullLogger.Instance);
                string At(string name) => File.Exists(Path.Combine(cut, name)) ? File.ReadAllText(Path.Combine(cut, name)) : "";
                string things = store.Db.Read(c => PanelDb.Scalar<string>(c, null, "SELECT group_concat(id) FROM things"))!;
                bool restored = Backup.LastRestore?.Problem == null;
                Assert.Equal(restored ? (NewPanel, "new logo", "new map", "backed-up") : (OldPanel, "old logo", "", "later"),
                    (At("panel.json"), At("branding/logo.png"), At("maps/de_dust2.webp"), things));
                if (restored)
                    done++;
                else
                {
                    undone++;
                    Assert.False(waiting);
                    Assert.Equal("The panel stopped while it went in.", Backup.LastRestore!.Problem);
                    Assert.Equal(Backup.LastRestore.Kept, Path.GetFileName(Assert.Single(Directory.GetFiles(cut, "restore-failed-*.zip"))));
                }
                foreach (string left in new[] { "*.restoring*", "*.replaced", "restore-underway.json*", "restore-pending*" })
                    Assert.Empty(Directory.GetFiles(cut, left, SearchOption.AllDirectories));
            }
            Assert.True(undone > 8 && done > 4, $"{undone} undone, {done} done");
        }
        finally
        {
            TestFolder.Delete(cuts);
        }
    }

    // Half-made copies a killed panel left go at the next start. Files that only look alike stay, a "panel.json.old" someone
    // made by hand too
    [Fact]
    public void LeftoversOfAKilledPanelGoAtTheNextStart()
    {
        string id = Guid.NewGuid().ToString("N");
        string[] left = { $"panel.db.backup-{id}", $"panel.db.backup-{id}-journal", $"restore-check-{id}.db", $"restore-check-{id}.db-wal", "restore-pending.zip.tmp",
            "panel.db.restoring", "branding/logo.png.restoring", "backgrounds/night.mp4.uploading" };
        string[] kept = { "panel.json", "panel.json.old", "panel.db.backup-before-the-update", "before-restore-20260101-120000.zip", "restore-failed-20260101-120000.zip",
            "branding/logo.png", "backgrounds/night.mp4" };
        foreach (string file in left.Concat(kept))
            Put(file, "{}");
        Start();

        Assert.Equal(kept.Order(), Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_dir, f).Replace('\\', '/')).Order());
    }

    // The sign-ins' tables are dropped from the copy, and what they held is gone from the file's bytes, not only from its tables
    [Fact]
    public void WhatIsLeftOutIsNotInTheFilesBytes()
    {
        Put("panel.json", "{}");
        string secret = string.Concat(Enumerable.Repeat(Guid.NewGuid().ToString("N"), 8));
        Rows("things", "things", "a");
        Rows("sessions", "sessions", Enumerable.Range(0, 200).Select(i => secret + i).ToArray());

        byte[] copy = File.ReadAllBytes(Unzip(Download(), "panel.db"));
        Assert.Equal(-1, copy.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)));
        Assert.True(copy.Length < 40_000, $"{copy.Length} bytes: the space they took is still there");
        Assert.Equal(200L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM sessions")));   // The panel's own still has them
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

    // Every kind of picture: also mission icons, which the owner's own game makes (tools/GameArt). One left out of the backup
    // (as in those from before icons were in them) stays as it is here
    [Fact]
    public async Task PicturesComeBack()
    {
        Put("panel.json", OldPanel);
        string[] pictures = ["branding/logo.png", "maps/de_dust2.jpg", "ranks/1.png", "icons/ak47.png", "backgrounds/harbour.webp"];
        foreach (string picture in pictures)
            Put(picture, "backed up");
        MemoryStream backup = Download();
        foreach (string picture in pictures)
            File.Delete(Path.Combine(_dir, picture));
        Assert.Null((await _backup.StageAsync(backup)).Problem);
        Start();
        Assert.All(pictures, picture => Assert.Equal("backed up", Read(picture)));

        Put("icons/ak47.png", "later");
        Assert.Null((await _backup.StageAsync(Zip(("panel.json", NewPanel), ("maps/de_dust2.jpg", "older")))).Problem);
        Start();
        Assert.Equal(("later", "older"), (Read("icons/ak47.png"), Read("maps/de_dust2.jpg")));
    }

    // One in a zip made by hand ran the start out of stack, and each start after it, as the zip still waits
    [Fact]
    public async Task AnSvgNestedWithoutEndIsLeftOut()
    {
        Put("panel.json", OldPanel);
        string nested = $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\">{string.Concat(Enumerable.Repeat("<g>", 100_000))}<path d=\"M0 0h1v1z\"/>{string.Concat(Enumerable.Repeat("</g>", 100_000))}</svg>";
        Assert.Null((await _backup.StageAsync(Zip(("panel.json", NewPanel), ("branding/logo.svg", nested)))).Problem);
        Start();
        Assert.Null(Backup.LastRestore?.Problem);
        Assert.Equal(NewPanel, Read("panel.json"));
        Assert.False(File.Exists(Path.Combine(_dir, "branding", "logo.svg")));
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

    // An old backup's files take the place of the records here (its stores', no other's); the same files with no restore are
    // an older panel's, and don't (PanelDb.Import)
    [Fact]
    public async Task OnlyARestoredOldFileReplacesTheRecords()
    {
        const string old = "[{\"id\":\"old\",\"kind\":\"report\",\"status\":\"OPEN\",\"created\":\"2026-12-01T00:00:00Z\"}]";
        Tickets Open() => new(_store, NullLogger<Tickets>.Instance);
        AuditLog Audit() => new(_store, NullLogger<AuditLog>.Instance);
        Put("panel.json", "{}");
        string here = "76561197960265728";
        Assert.Null(Open().Add(new Tickets.Ticket { Id = "here", Kind = "report", SteamId = here, TargetSteamId = "76561197960265729", Text = "Aimbot", Reason = "cheating", Server = "main" }));
        Audit().Write("Ann (1)", "sign in", null, true, "");

        Put("tickets.json", old);
        Put("audit.jsonl", "{\"at\":\"2026-12-01T00:00:00Z\",\"who\":\"Bob (2)\",\"what\":\"permissions\",\"ok\":true,\"detail\":\"\"}\\n");
        Assert.Null(Open().Find("old"));
        Assert.Equal("sign in", Assert.Single(Audit().Since(DateTimeOffset.MinValue)).What);
        Assert.Single(_store.Db.NotImported());

        await _backup.StageAsync(Zip(("panel.json", "{}"), ("tickets.json", old)));
        Start();
        Tickets restored = Open();
        Assert.NotNull(restored.Find("old"));
        Assert.Equal(1L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM tickets")));
        Assert.Equal("sign in", Assert.Single(Audit().Since(DateTimeOffset.MinValue)).What);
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
        Rows("history", "history_players", "p1", new string('x', 9000) + "left-behind");
        Rows("seasons", "seasons_start", "s1");   // The hall of fame, counted from it

        string copy = Unzip(Download(history: false), "panel.db");
        Assert.Equal(0L, InFile<long>(copy, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE 'history%' OR name LIKE 'seasons%'"));
        Assert.Equal(0L, InFile<long>(copy, "SELECT COUNT(*) FROM schema WHERE store IN ('history', 'seasons')"));
        Assert.DoesNotContain("left-behind", Encoding.Latin1.GetString(File.ReadAllBytes(copy)));   // Nor in its free space
        Rows("history", "history_players", "p1");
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
        Rows("seasons", "seasons_start", "s2");

        await _backup.StageAsync(backup);
        Start();

        Assert.Null(Backup.LastRestore?.Problem);
        Assert.Equal("a", Here("things"));
        Assert.Equal("p1,p2", Here("history_players"));
        Assert.Equal("s2", Here("seasons_start"));
        Assert.Equal(2L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT version FROM schema WHERE store = 'history'")));
        Assert.Equal(1L, _store.Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'history_players_id'")));
    }

    // A backup without history from a panel that still put the hall of fame in it: the one here stays with the history here,
    // or a month's start from the zip would be counted with play time it never saw
    [Fact]
    public async Task TheHallOfFameStaysWithTheHistoryItsCountedFrom()
    {
        Put("panel.json", "{}");
        Rows("history", "history_players", "p1");
        Rows("seasons", "seasons_start", "here");
        byte[] theirs = OtherPanel(db => Rows(db, "seasons", "seasons_start", "theirs"));

        var (problem, _) = await _backup.StageAsync(ZipBytes(("panel.json", Encoding.UTF8.GetBytes("{}")), ("panel.db", theirs)));
        Assert.Null(problem);
        Start();

        Assert.Null(Backup.LastRestore?.Problem);
        Assert.Equal(("p1", "here"), (Here("history_players"), Here("seasons_start")));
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

    // ---------- Streamed to the response, triggers and views, old restore zips ----------

    // "Download backup" goes straight to the response, which takes no synchronous write (Kestrel refuses them), and
    // restores as the file one did. Pictures are packed already, so they go in as they are; text is packed
    [Fact]
    public async Task AStreamedBackupRestores()
    {
        Put("panel.json", OldPanel);
        Rows("things", "things", "backed-up");
        Put("maps/de_dust2.png", new string('a', 400_000));
        Put("maps/logo.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\">" + new string(' ', 20000) + "<rect width=\"10\" height=\"10\"/></svg>");
        var response = new AsyncOnlyStream();
        await _backup.WriteAsync(response, history: true, media: true, secrets: false);
        Assert.InRange(response.Largest, 1, 128 * 1024);   // Sent in pieces as it was made (the picture alone is 400 KB)
        Rows("things", "things", "later");

        var backup = new MemoryStream(response.Written.ToArray());
        using (var zip = new ZipArchive(backup, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.Equal(new[] { "maps/de_dust2.png", "maps/logo.svg", "panel.db", "panel.json" }, zip.Entries.Select(e => e.FullName).Order());
            ZipArchiveEntry picture = zip.GetEntry("maps/de_dust2.png")!, drawing = zip.GetEntry("maps/logo.svg")!;
            Assert.True(picture.CompressedLength >= picture.Length);
            Assert.True(drawing.CompressedLength < drawing.Length / 10);
        }
        backup.Position = 0;
        var (problem, files) = await _backup.StageAsync(backup);
        Assert.Null(problem);
        Assert.Equal(4, files);
        Start();

        Assert.Null(Backup.LastRestore?.Problem);
        Assert.Equal("backed-up", Here("things"));
        NothingLeftBehind();
    }

    // A trigger or view runs inside the panel's own reads and writes: one a zip made by hand adds (here one that empties a
    // table at each new row) is refused at upload and again at the start; one the panel here has too goes in
    [Theory]
    [InlineData("CREATE TRIGGER things_wipe AFTER INSERT ON things BEGIN DELETE FROM things; END")]
    [InlineData("CREATE VIEW things_all AS SELECT id FROM things")]
    public async Task RefusesTriggersAndViewsThisPanelDoesNotHave(string extra)
    {
        const string Refused = "The backup's panel.db has triggers or views this panel doesn't have. Use a zip from \"Download backup\".";
        Put("panel.json", OldPanel);
        Rows("things", "things", "here");
        byte[] theirs = OtherPanel(db =>
        {
            Rows(db, "things", "things", "theirs");
            db.Write((c, t) => PanelDb.Execute(c, t, extra));
        });

        var (problem, _) = await _backup.StageAsync(ZipBytes(("panel.json", Encoding.UTF8.GetBytes(NewPanel)), ("panel.db", theirs)));
        Assert.Equal(Refused, problem);
        Assert.False(_backup.Pending);

        // Put there by hand, past the upload's check
        using (FileStream pending = File.Create(Path.Combine(_dir, "restore-pending.zip")))
            ZipBytes(("panel.json", Encoding.UTF8.GetBytes(NewPanel)), ("panel.db", theirs)).CopyTo(pending);
        Start();
        Assert.Equal(Refused, Backup.LastRestore?.Problem);
        Assert.Equal(OldPanel, Read("panel.json"));
        Assert.Equal("here", Here("things"));
        NothingLeftBehind();

        // The same one here: a backup of this panel's
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, extra));
        (problem, _) = await _backup.StageAsync(ZipBytes(("panel.json", Encoding.UTF8.GetBytes(NewPanel)), ("panel.db", theirs)));
        Assert.Null(problem);
    }

    // Each before-restore and restore-failed zip is a whole backup: the newest 3 of each stay, the one just made among them
    [Fact]
    public async Task KeepsTheNewestThreeRestoreZips()
    {
        Put("panel.json", OldPanel);
        foreach (string day in new[] { "20200101", "20200102", "20200103", "20200104" })
        {
            Put($"before-restore-{day}-120000.zip", "old");
            Put($"restore-failed-{day}-120000.zip", "old");
        }
        await _backup.StageAsync(Zip(("panel.json", NewPanel)));
        Start();

        Assert.Null(Backup.LastRestore?.Problem);
        string[] before = Directory.GetFiles(_dir, "before-restore-*.zip").Select(Path.GetFileName).Order().ToArray()!;
        Assert.Equal(3, before.Length);
        Assert.Equal(new[] { "before-restore-20200103-120000.zip", "before-restore-20200104-120000.zip" }, before[..2]);
        Assert.DoesNotContain("before-restore-2020", before[2]);   // The one this restore made
        Assert.Equal(new[] { "restore-failed-20200102-120000.zip", "restore-failed-20200103-120000.zip", "restore-failed-20200104-120000.zip" },
            Directory.GetFiles(_dir, "restore-failed-*.zip").Select(Path.GetFileName).Order());

        Put("restore-pending.zip", "not a zip");   // A failed one keeps its zip, and the newest 3
        Start();
        string[] failed = Directory.GetFiles(_dir, "restore-failed-*.zip").Select(Path.GetFileName).Order().ToArray()!;
        Assert.Equal(3, failed.Length);
        Assert.Contains(Backup.LastRestore?.Kept, failed);
    }

    // A response stream as Kestrel's: it can't seek, and refuses synchronous writes
    private sealed class AsyncOnlyStream : Stream
    {
        public MemoryStream Written { get; } = new();
        public long Largest { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new InvalidOperationException("Synchronous operations are disallowed.");
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous operations are disallowed.");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new InvalidOperationException("Synchronous operations are disallowed.");
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Written.Write(buffer.Span);
            Largest = Math.Max(Largest, buffer.Length);
            return ValueTask.CompletedTask;
        }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
