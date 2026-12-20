using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// The panel's records in one SQLite file, data/panel.db: tickets, notes, notices, sign-ins, people's settings, loadouts, tasks,
// the audit log and the history (players, counts, chat, maps). Settings stay files: panel.json (admins, tokens, the site) and
// discord.json (a secret), so they can still be read and fixed by hand.
//
// How a store uses it:
//  - Ensure(store, steps) when it starts: creates its tables, or brings them up to date. Steps only ever get added at the end;
//    one that ran is never changed. Each store keeps its version in the schema table under its own name.
//  - Import(store, file, ...) right after: a store's old JSON file, when there is one, replaces its rows and is then deleted.
//    The store's name is its old file's ("tickets" for tickets.json).
//  - Write(...) for each change: the rows that changed, in one transaction, never the whole store.
//  - Read(...) for queries. Connections come from a pool: open one per call, don't keep one.
// WAL lets pages read while an agent's status is written; busy_timeout makes a second writer wait rather than fail.
public sealed class PanelDb
{
    public const string FileName = "panel.db";

    private readonly string _connection;
    private readonly object _setup = new();
    private bool _ready;

    public PanelDb(string dataDirectory)
    {
        DataDirectory = dataDirectory;
        Path = System.IO.Path.Combine(dataDirectory, FileName);
        _connection = new SqliteConnectionStringBuilder { DataSource = Path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true }.ToString();
    }

    public string DataDirectory { get; }
    public string Path { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        if (!_ready)
            Setup(connection);
        using var pragmas = connection.CreateCommand();
        pragmas.CommandText = "PRAGMA busy_timeout = 10000; PRAGMA foreign_keys = ON;";
        pragmas.ExecuteNonQuery();
        return connection;
    }

    // Once per file: WAL (kept in the file itself), freed space that Shrink can give back (only takes on a new file, before its
    // first table) and the table of each store's version and imports
    private void Setup(SqliteConnection connection)
    {
        lock (_setup)
        {
            if (_ready)
                return;
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA auto_vacuum = INCREMENTAL;
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                CREATE TABLE IF NOT EXISTS schema (store TEXT PRIMARY KEY, version INTEGER NOT NULL, imported TEXT);
                """;
            command.ExecuteNonQuery();
            _ready = true;
        }
    }

    // A store's tables: runs the steps it hasn't run yet (steps[0] takes it to version 1, and so on), each with its version
    public void Ensure(string store, params string[] steps)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        int version = Scalar<long?>(connection, transaction, "SELECT version FROM schema WHERE store = @store", ("@store", store)) is long v ? (int)v : 0;
        if (version > steps.Length)
            throw new InvalidOperationException($"panel.db has {store} at version {version}, newer than this panel knows ({steps.Length}). Update the panel.");
        for (int step = version; step < steps.Length; step++)
            Execute(connection, transaction, steps[step]);
        if (version < steps.Length)
            Execute(connection, transaction, "INSERT INTO schema (store, version) VALUES (@store, @version) ON CONFLICT (store) DO UPDATE SET version = @version",
                ("@store", store), ("@version", steps.Length));
        transaction.Commit();
    }

    // A store's JSON file (or folder) in the data folder: the old format, from before panel.db or from an old backup restored.
    // It replaces the store's records: import deletes the store's rows and writes the file's, in one transaction, and once that
    // is saved the file is deleted. Nothing to do when it isn't there; true when it went in.
    // A file import couldn't read is set aside by JsonFile as it reads (<name>.corrupt-<time>.json, listed under Status) and
    // stays: when nothing else came in, the store keeps the rows it had, and the file, fixed and renamed back, goes in on the
    // next start.
    public bool Import(string store, string file, Action<SqliteConnection, SqliteTransaction> import)
    {
        string path = System.IO.Path.Combine(DataDirectory, file);
        if (!HasRecords(path))
            return false;
        using (SqliteConnection connection = Open())
        {
            using SqliteTransaction transaction = connection.BeginTransaction();
            import(connection, transaction);
            if (!HasRecords(path))
                return false;   // All of it set aside as unreadable: rolled back
            Execute(connection, transaction, "INSERT INTO schema (store, version, imported) VALUES (@store, 0, @at) ON CONFLICT (store) DO UPDATE SET imported = @at",
                ("@store", store), ("@at", DateTimeOffset.UtcNow.ToString("O")));
            transaction.Commit();
        }
        Remove(path);
        return true;
    }

    public void Write(Action<SqliteConnection, SqliteTransaction> work)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        work(connection, transaction);
        transaction.Commit();
    }

    public T Read<T>(Func<SqliteConnection, T> read)
    {
        using SqliteConnection connection = Open();
        return read(connection);
    }

    // A command with its parameters (name, value: null goes in as NULL)
    public static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    public static T? Scalar<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        object? value = command.ExecuteScalar();
        if (value == null || value is DBNull)
            return default;
        Type type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, type, System.Globalization.CultureInfo.InvariantCulture);
    }

    // A copy of the whole database, consistent while the panel keeps writing (SQLite's online backup), for Backup
    public void CopyTo(string file)
    {
        using SqliteConnection source = Open();
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        target.Open();
        source.BackupDatabase(target);
    }

    // After a cleanup: gives back the space its deletes freed (otherwise kept for what's written next), so the size Status
    // shows is what's held. Does nothing on a file made before auto_vacuum was set.
    public void Shrink() => Write((c, t) => Execute(c, t, "PRAGMA incremental_vacuum"));

    // Lets go of the file (pooled connections keep it open): before a restore replaces it, and in tests before their folder goes
    public static void Release() => SqliteConnection.ClearAllPools();

    // An old file still to import, or a folder with one in it. Not a file JsonFile set aside as unreadable, nor the .tmp of a
    // save the old panel didn't finish (the file it was replacing is the good one)
    private static bool HasRecords(string path) =>
        File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any(Imports);

    private static bool Imports(string file) =>
        !System.IO.Path.GetFileName(file).Contains(JsonFile.Aside, StringComparison.Ordinal) && !file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    // The old file once its records are in, with the .tmp an unfinished save left beside it. A folder goes with everything in it
    // but the files set aside as unreadable, which stay where Status finds them
    private static void Remove(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
        if (File.Exists(path + ".tmp"))
            File.Delete(path + ".tmp");
        if (!Directory.Exists(path))
            return;
        foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
            if (Imports(file) || file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                File.Delete(file);
        foreach (string folder in Directory.GetDirectories(path, "*", SearchOption.AllDirectories).OrderByDescending(f => f.Length).Append(path))
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
    }
}
