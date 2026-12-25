using GmmPanel.Data;

namespace GmmPanel.Tests;

// data/panel.db: each store's tables by version, and its old JSON file imported, then deleted
public sealed class PanelDbTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public PanelDbTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TestFolder.Delete(_dir);

    [Fact]
    public void RunsOnlyTheStepsNotRunYet()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('a')"));
        // A later panel adds a step: the first isn't run again (it would fail: the table is there)
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)", "ALTER TABLE things ADD COLUMN name TEXT NOT NULL DEFAULT ''");

        Assert.Equal(1L, db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM things WHERE name = ''")));
        Assert.Equal(2L, db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT version FROM schema WHERE store = 'things'")));
    }

    // Every connection, not only the first: SQLite's own default waits for the disk on each commit
    [Fact]
    public void EveryConnectionIsSetUpTheSame()
    {
        var db = new PanelDb(_dir);
        using var first = db.Open();
        using var second = db.Open();
        foreach (var connection in new[] { first, second })
        {
            Assert.Equal(1L, PanelDb.Scalar<long>(connection, null, "PRAGMA synchronous"));   // NORMAL
            Assert.Equal(1L, PanelDb.Scalar<long>(connection, null, "PRAGMA foreign_keys"));
            Assert.Equal(10000L, PanelDb.Scalar<long>(connection, null, "PRAGMA busy_timeout"));
            Assert.Equal("wal", PanelDb.Scalar<string>(connection, null, "PRAGMA journal_mode"));
        }
    }

    private static readonly string[] Steps = { "CREATE TABLE things (id TEXT PRIMARY KEY)", "ALTER TABLE things ADD COLUMN name TEXT", "ALTER TABLE things ADD COLUMN size INTEGER", "ALTER TABLE things ADD COLUMN age INTEGER" };

    private List<string> Copies() => Directory.GetFiles(_dir, "before-update-*").OrderBy(File.GetLastWriteTimeUtc).ToList();

    // A later panel changing the tables: the database from before is kept, whole, for going back; once a start, the newest two
    [Fact]
    public void AnUpdateKeepsTheDatabaseFromBefore()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", Steps[..1]);
        db.Ensure("others", "CREATE TABLE others (id TEXT)");
        db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('a')"));
        Assert.Empty(Copies());   // New tables change nothing an older panel reads

        db = new PanelDb(_dir);
        db.Ensure("things", Steps[..2]);
        db.Ensure("others", "CREATE TABLE others (id TEXT)", "ALTER TABLE others ADD COLUMN name TEXT");
        string copy = Assert.Single(Copies());
        string old = Path.Combine(_dir, "old");
        Directory.CreateDirectory(old);
        File.Copy(copy, Path.Combine(old, PanelDb.FileName));
        var before = new PanelDb(old);
        before.Ensure("things", Steps[..1]);   // The panel before starts on it
        before.Ensure("others", "CREATE TABLE others (id TEXT)");
        Assert.Equal("a", before.Read(c => PanelDb.Scalar<string>(c, null, "SELECT id FROM things")));
        PanelDb.Release(old);

        new PanelDb(_dir).Ensure("things", Steps[..2]);   // Nothing to update: no copy
        Assert.Single(Copies());
        new PanelDb(_dir).Ensure("things", Steps[..3]);
        new PanelDb(_dir).Ensure("things", Steps);
        Assert.Equal(2, Copies().Count);
        Assert.DoesNotContain(copy, Copies());
        Assert.Equal(4L, db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT version FROM schema WHERE store = 'things'")));

        // A month on they go, with what a kill left
        File.WriteAllText(Path.Combine(_dir, "before-update-1.db.tmp"), "");
        foreach (string file in Copies())
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-31));
        db.PruneCopies();
        Assert.Empty(Copies());
    }

    // No room for the copy: said in the log, and the update goes on
    [Fact]
    public void AnUpdateGoesOnWithoutItsCopy()
    {
        new PanelDb(_dir).Ensure("things", Steps[..1]);
        var log = new Lines();
        var db = new PanelDb(_dir, () => log) { CopiesIn = Path.Combine(_dir, "nowhere") };
        db.Ensure("things", Steps[..2]);
        Assert.Contains("couldn't be copied", Assert.Single(log.All));
        Assert.Equal(2L, db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT version FROM schema WHERE store = 'things'")));
        Assert.Empty(Copies());
    }

    [Fact]
    public void RefusesADatabaseFromANewerPanel()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT)", "CREATE INDEX things_id ON things (id)");
        Assert.Throws<InvalidOperationException>(() => db.Ensure("things", "CREATE TABLE things (id TEXT)"));
    }

    [Fact]
    public void AnOldFileReplacesTheRowsAndIsDeleted()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        void Import(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction t)
        {
            PanelDb.Execute(c, t, "DELETE FROM things");
            foreach (string id in System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(_dir, "things.json")))!)
                PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES (@id)", ("@id", id));
        }
        Assert.False(db.Import("things", "things.json", Import));   // None there

        File.WriteAllText(Path.Combine(_dir, "things.json"), """["a","b"]""");
        File.WriteAllText(Path.Combine(_dir, "things.json.tmp"), "half a save");
        Assert.True(db.Import("things", "things.json", Import));
        Assert.Empty(Directory.GetFileSystemEntries(_dir, "things*"));
        // An old backup restored puts one back: it replaces what's there
        File.WriteAllText(Path.Combine(_dir, "things.json"), """["c"]""");
        Assert.True(db.Import("things", "things.json", Import));
        Assert.False(File.Exists(Path.Combine(_dir, "things.json")));
        Assert.Equal("c", db.Read(c => PanelDb.Scalar<string>(c, null, "SELECT group_concat(id) FROM things")));
    }

    // A file the store can't read is set aside by JsonFile as it reads: it stays for the owner, and the rows stay as they were
    [Fact]
    public void AnUnreadableFileKeepsTheRowsAndStays()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('kept')"));
        File.WriteAllText(Path.Combine(_dir, "things.json"), "[");

        Assert.False(db.Import("things", "things.json", (c, t) =>
        {
            PanelDb.Execute(c, t, "DELETE FROM things");
            Assert.Empty(JsonFile.Load<List<string>>(Path.Combine(_dir, "things.json"), new(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance));
        }));

        Assert.Equal("kept", db.Read(c => PanelDb.Scalar<string>(c, null, "SELECT id FROM things")));
        Assert.Single(JsonFile.Unreadable(_dir));
    }

    // A folder (history) goes once imported, but for what was set aside as unreadable; that alone isn't imported again
    [Fact]
    public void AnImportedFolderKeepsOnlyWhatWasSetAside()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        string folder = Path.Combine(_dir, "things");
        Directory.CreateDirectory(Path.Combine(folder, "chat"));
        File.WriteAllText(Path.Combine(folder, "players.json"), "[");
        File.WriteAllText(Path.Combine(folder, "players.json.tmp"), "half a save");
        File.WriteAllText(Path.Combine(folder, "chat", "2026-12-20.jsonl"), "{}");
        int runs = 0;
        void Import(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction t)
        {
            runs++;
            JsonFile.Load<List<string>>(Path.Combine(folder, "players.json"), new(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('chat')");
        }

        Assert.True(db.Import("things", "things", Import));
        string kept = Assert.Single(Directory.GetFileSystemEntries(folder));
        Assert.Contains(JsonFile.Aside, kept);
        Assert.False(db.Import("things", "things", Import));
        Assert.Equal(1, runs);
    }

    // A file another program holds open (a sync tool, an antivirus) can't go yet: the panel starts all the same, and at the
    // next start the same file isn't imported over what came since, only deleted
    [Fact]
    public void AFileThatCantGoYetIsntImportedTwice()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        string file = Path.Combine(_dir, "things.json");
        File.WriteAllText(file, """["a"]""");

        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))   // On Windows, this keeps it where it is
            Assert.True(db.Import("things", "things.json", (c, t) => Replace(c, t, file)));
        db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('since')"));

        Assert.False(db.Import("things", "things.json", (c, t) => Replace(c, t, file)));
        Assert.Equal("a,since", Ids(db));
        Assert.Empty(Directory.GetFileSystemEntries(_dir, "things*"));
    }

    // The same for a folder (history): one of its files held open keeps the whole folder, so no part of it is imported again
    [Fact]
    public void AFolderThatCantGoYetIsntImportedTwice()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        string folder = Path.Combine(_dir, "things");
        Directory.CreateDirectory(Path.Combine(folder, "chat"));
        File.WriteAllText(Path.Combine(folder, "chat", "a.json"), """["a"]""");
        File.WriteAllText(Path.Combine(folder, "chat", "b.json"), """["b"]""");
        File.WriteAllText(Path.Combine(folder, "players.corrupt-20261220-120000.json"), "[");
        void Import(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction t)
        {
            PanelDb.Execute(c, t, "DELETE FROM things");
            foreach (string file in Directory.GetFiles(Path.Combine(folder, "chat")))
                foreach (string id in System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(file))!)
                    PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES (@id)", ("@id", id));
        }

        using (new FileStream(Path.Combine(folder, "chat", "b.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(db.Import("things", "things", Import));
        db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('since')"));

        Assert.False(db.Import("things", "things", Import));
        Assert.Equal("a,b,since", Ids(db));
        string kept = Assert.Single(Directory.GetFileSystemEntries(folder));
        Assert.Contains(JsonFile.Aside, kept);
        Assert.False(Directory.Exists(folder + ".imported"));
    }

    private static void Replace(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction t, string file)
    {
        PanelDb.Execute(c, t, "DELETE FROM things");
        foreach (string id in System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(file))!)
            PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES (@id)", ("@id", id));
    }

    private static string? Ids(PanelDb db) => db.Read(c => PanelDb.Scalar<string>(c, null, "SELECT group_concat(id) FROM (SELECT id FROM things ORDER BY id)"));

    // What the cleanup deletes is given back to the disk, so Status shows what's held
    [Fact]
    public void ShrinkGivesBackWhatWasDeleted()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id INTEGER PRIMARY KEY, text TEXT)");
        db.Write((c, t) =>
        {
            for (int i = 0; i < 2000; i++)
                PanelDb.Execute(c, t, "INSERT INTO things (text) VALUES (@text)", ("@text", new string('x', 500)));
        });
        db.Write((c, t) => PanelDb.Execute(c, t, "DELETE FROM things"));
        Assert.True(db.Read(c => PanelDb.Scalar<long>(c, null, "PRAGMA freelist_count")) > 100);

        db.Shrink();

        Assert.Equal(2L, db.Read(c => PanelDb.Scalar<long>(c, null, "PRAGMA auto_vacuum")));   // Incremental
        Assert.Equal(0L, db.Read(c => PanelDb.Scalar<long>(c, null, "PRAGMA freelist_count")));
    }

    [Fact]
    public void AFailedImportLeavesNothingHalfDone()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        File.WriteAllText(Path.Combine(_dir, "things.json"), "[]");

        Assert.ThrowsAny<Exception>(() => db.Import("things", "things.json", (c, t) =>
        {
            PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('a')");
            throw new InvalidDataException("bad file");
        }));

        // Rolled back, still there to try again
        Assert.Equal(0L, db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM things")));
        Assert.True(File.Exists(Path.Combine(_dir, "things.json")));
    }

    [Fact]
    public void CopiesTheWholeDatabase()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('a')"));
        string copy = Path.Combine(_dir, "copy.db");

        db.CopyTo(copy);

        Assert.Equal(1L, new PanelDbFile(copy).Count("things"));
    }

    // Reads one table's size from another database file
    private sealed record PanelDbFile(string File)
    {
        public long Count(string table)
        {
            using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={File};Pooling=False");
            c.Open();
            return PanelDb.Scalar<long>(c, null, $"SELECT COUNT(*) FROM {table}");
        }
    }
}
