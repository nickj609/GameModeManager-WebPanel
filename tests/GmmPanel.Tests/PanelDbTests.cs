using GmmPanel.Data;

namespace GmmPanel.Tests;

// data/panel.db: each store's tables by version, and its old JSON file imported once, then kept in data/imported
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

    [Fact]
    public void RefusesADatabaseFromANewerPanel()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT)", "CREATE INDEX things_id ON things (id)");
        Assert.Throws<InvalidOperationException>(() => db.Ensure("things", "CREATE TABLE things (id TEXT)"));
    }

    [Fact]
    public void AnOldFileReplacesTheRowsAndIsKept()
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
        Assert.True(db.Import("things", "things.json", Import));
        Assert.False(File.Exists(Path.Combine(_dir, "things.json")));
        Assert.True(File.Exists(Path.Combine(_dir, PanelDb.ImportedFolder, "things.json")));
        // An old backup restored puts one back: it replaces what's there, and is kept beside the first
        File.WriteAllText(Path.Combine(_dir, "things.json"), """["c"]""");
        Assert.True(db.Import("things", "things.json", Import));
        Assert.True(File.Exists(Path.Combine(_dir, PanelDb.ImportedFolder, "things-2.json")));
        Assert.Equal("c", db.Read(c => PanelDb.Scalar<string>(c, null, "SELECT group_concat(id) FROM things")));
    }

    // A file the store couldn't read was set aside by JsonFile while importing: nothing left to move
    [Fact]
    public void AnUnreadableFileSetAsideIsLeftWhereItIs()
    {
        var db = new PanelDb(_dir);
        db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
        File.WriteAllText(Path.Combine(_dir, "things.json"), "[");
        Assert.True(db.Import("things", "things.json", (c, t) =>
            Assert.Empty(JsonFile.Load<List<string>>(Path.Combine(_dir, "things.json"), new(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance))));
        Assert.Single(JsonFile.Unreadable(_dir));
        Assert.False(Directory.Exists(Path.Combine(_dir, PanelDb.ImportedFolder)));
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
