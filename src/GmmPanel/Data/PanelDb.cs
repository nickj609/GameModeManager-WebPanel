using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// The panel's records in one SQLite file, data/panel.db: tickets, notes, notices, sign-ins, people's settings, loadouts, tasks,
// the audit log and the history (players, counts, chat, maps). Settings stay files: panel.json (admins, tokens, the site) and
// discord.json (a secret), so they can still be read and fixed by hand.
//
// How a store uses it:
//  - Ensure(store, steps) when it starts: creates its tables, or brings them up to date. Steps only ever get added at the end;
//    one that ran is never changed. Each store keeps its version in the schema table under its own name.
//  - Import(store, file, ...) right after: a store's old JSON file, when there is one, goes in and is then deleted. Over rows
//    already there only when it's expected (Expect); any other is an older panel's and is kept aside.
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
    private readonly Func<ILogger?> _logger;
    private bool _copied;   // Under _setup: this start's copy from before an update is made (or was tried)

    // logger: asked when there's something to say, as the store is made before the panel has one
    public PanelDb(string dataDirectory, Func<ILogger?>? logger = null)
    {
        _logger = logger ?? (() => null);
        DataDirectory = CopiesIn = dataDirectory;
        Path = System.IO.Path.Combine(dataDirectory, FileName);
        _connection = Pooled(Path);
    }

    private static string Pooled(string file) => new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true }.ToString();

    public string DataDirectory { get; }
    public string Path { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        if (!_ready)
            Setup(connection);
        // These belong to the connection, not the file, so each one sets them. NORMAL is safe with WAL: a power cut can lose the
        // last commits but never damages the file, and a commit doesn't wait for an SD card to write it out (FULL, the default)
        using var pragmas = connection.CreateCommand();
        pragmas.CommandText = "PRAGMA busy_timeout = 10000; PRAGMA foreign_keys = ON; PRAGMA synchronous = NORMAL;";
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
                CREATE TABLE IF NOT EXISTS schema (store TEXT PRIMARY KEY, version INTEGER NOT NULL, imported TEXT);
                """;
            command.ExecuteNonQuery();
            _ready = true;
        }
    }

    // A store's tables: runs the steps it hasn't run yet (steps[0] takes it to version 1, and so on), each with its version.
    // Before a step changes a table that's in use, the database is copied (KeepCopy), as an older panel can't read it after
    public void Ensure(string store, params string[] steps)
    {
        using SqliteConnection connection = Open();
        if (Scalar<long?>(connection, null, "SELECT version FROM schema WHERE store = @store", ("@store", store)) is long before && before > 0 && before < steps.Length)
            KeepCopy(connection);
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

    // The database as it was before this start changes it, for going back a version (Installation, "Going back a version") or
    // on an old file that took its rows' place (Import): once a start, whichever store changes first, as
    // before-update-<time>.db. VACUUM INTO writes it whole and compact while others read; it gets its name only once it's on
    // the disk.
    // One that can't be made (a full disk) is said in the log and the update goes on: the steps only add, and run in one
    // transaction that leaves everything as it was if one fails, while a panel that refused to start would have Docker
    // start it over and over with no page to say why
    private const string CopyName = "before-update-";
    private const int KeepCopies = 2;
    private static readonly TimeSpan KeepCopiesFor = TimeSpan.FromDays(30);
    internal string CopiesIn { get; init; }   // The data folder, but for a test

    private void KeepCopy(SqliteConnection connection)
    {
        lock (_setup)
        {
            if (_copied)
                return;
            _copied = true;
            string stamp = PanelTime.Now.ToString("yyyyMMdd-HHmmss"), file = System.IO.Path.Combine(CopiesIn, $"{CopyName}{stamp}.db");
            for (int n = 2; File.Exists(file); n++)
                file = System.IO.Path.Combine(CopiesIn, $"{CopyName}{stamp}-{n}.db");
            string temp = file + ".tmp";
            try
            {
                File.Delete(temp);
                Execute(connection, null, "VACUUM INTO @file", ("@file", temp));
                using (var written = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite))
                    written.Flush(flushToDisk: true);
                File.Move(temp, file);
                _logger()?.LogInformation("panel.db is copied to {File} before this start changes it, for going back", System.IO.Path.GetFileName(file));
                PruneCopies();
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
            {
                _logger()?.LogWarning("panel.db couldn't be copied before this start changes it ({Error}). The start goes on, but going back needs a backup", error.Message);
                Quietly(() => File.Delete(temp));
            }
        }
    }

    // The newest two copies stay, for a month: they hold chat and players that the panel itself has forgotten since. An older
    // panel's files that weren't imported (SetApart) go after a month too, and what a copy cut short by a kill left at once
    // (DataCleanup asks every 6 hours)
    internal void PruneCopies()
    {
        if (!Directory.Exists(CopiesIn))
            return;
        var copies = Directory.GetFiles(CopiesIn, CopyName + "*.db").Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        var left = Directory.GetFiles(CopiesIn, CopyName + "*.db.tmp").Select(f => new FileInfo(f)).Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1));
        foreach (FileInfo old in copies.Skip(KeepCopies).Concat(copies.Take(KeepCopies).Where(f => f.LastWriteTimeUtc < DateTime.UtcNow - KeepCopiesFor)).Concat(left).ToList())
            Quietly(old.Delete);
        foreach (string folder in NotImported().Where(f => Directory.GetLastWriteTimeUtc(f) < DateTime.UtcNow - KeepCopiesFor))
            Quietly(() => Directory.Delete(folder, recursive: true));
    }

    private static void Quietly(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    // A store's JSON file (or folder) in the data folder: the old format, from before panel.db or from an old backup restored.
    // It replaces the store's records: import deletes the store's rows and writes the file's, in one transaction, and once that
    // is saved the file is deleted. Nothing to do when it isn't there; true when it went in.
    // Rows already there are replaced only by a file that's expected (Expect), and the database is copied first (KeepCopy).
    // Any other comes from an older panel started again on this folder: it can't read panel.db, so it began empty, and its
    // few records must not take the place of all of these. It's kept in not-imported-<time> (SetApart).
    // A file import couldn't read is set aside by JsonFile as it reads (<name>.corrupt-<time>.json, listed under Status) and
    // stays: when nothing else came in, the store keeps the rows it had, and the file, fixed and renamed back, goes in on the
    // next start.
    // A file that can't be deleted yet (a sync tool or an antivirus has it open) is left, and the panel starts all the same.
    // Its mark (names, sizes and times) is kept in schema, so at the next start it isn't imported over what came since, only
    // deleted; once it's gone the mark is too, so the same old backup restored again later still goes in.
    public bool Import(string store, string file, Action<SqliteConnection, SqliteTransaction> import)
    {
        string path = System.IO.Path.Combine(DataDirectory, file);
        Sweep(path);
        bool imported = false;
        using (SqliteConnection connection = Open())
        {
            string? last = Scalar<string?>(connection, null, "SELECT imported FROM schema WHERE store = @store", ("@store", store));
            if (!HasRecords(path))
            {
                RemoveEmptyFolders(path);
                // One set aside may be fixed and put back; with none, nothing is waited for any more
                if (HasSetAside(path) != (last == Expected))
                    Execute(connection, null, "UPDATE schema SET imported = @mark WHERE store = @store", ("@store", store), ("@mark", HasSetAside(path) ? Expected : null));
                return false;
            }
            if (last != Mark(path))
            {
                if (HasRows(connection, store))
                {
                    if (last != Expected)
                    {
                        SetApart(path);
                        return false;
                    }
                    KeepCopy(connection);
                }
                using SqliteTransaction transaction = connection.BeginTransaction();
                import(connection, transaction);
                if (!HasRecords(path))
                {
                    // All of it set aside as unreadable: rolled back, and it may come back fixed
                    transaction.Rollback();
                    Expect(connection, store);
                    return false;
                }
                Execute(connection, transaction, "INSERT INTO schema (store, version, imported) VALUES (@store, 0, @mark) ON CONFLICT (store) DO UPDATE SET imported = @mark",
                    ("@store", store), ("@mark", Mark(path)));
                transaction.Commit();
                imported = true;
            }
        }
        if (Remove(path))
            Write((c, t) => Execute(c, t, "UPDATE schema SET imported = @at WHERE store = @store", ("@store", store),
                ("@at", HasSetAside(path) ? Expected : DateTimeOffset.UtcNow.ToString("O"))));
        return imported;
    }

    // A store's old file may come and replace its rows: a backup from before panel.db going in (Backup), or one set aside as
    // unreadable that the owner fixes and names back. Kept in schema until the file came, or there's nothing left to wait for
    private const string Expected = "expected";

    internal static void Expect(SqliteConnection connection, string store) =>
        Execute(connection, null, "UPDATE schema SET imported = @mark WHERE store = @store", ("@store", store), ("@mark", Expected));

    // Whether any of a store's tables has a row (they all start with its name)
    private static bool HasRows(SqliteConnection connection, string store)
    {
        var tables = new List<string>();
        using (SqliteCommand list = Command(connection, null, "SELECT name FROM sqlite_master WHERE type = 'table' AND substr(name, 1, length(@store)) = @store", ("@store", store)))
        using (SqliteDataReader read = list.ExecuteReader())
            while (read.Read())
                tables.Add(read.GetString(0));
        return tables.Any(table => Scalar<long>(connection, null, $"SELECT EXISTS (SELECT 1 FROM \"{table}\")") != 0);
    }

    // An older panel's file (or folder), out of the way: into not-imported-<time>, one folder a start, for a month (PruneCopies).
    // To have its records after all: Installation, "Going back a version". One that can't be moved yet waits for the next start
    private const string ApartName = "not-imported-";
    private string? _apart;   // Under _setup

    private void SetApart(string path)
    {
        lock (_setup)
        {
            string name = System.IO.Path.GetFileName(path);
            try
            {
                if (_apart == null)
                {
                    string folder = System.IO.Path.Combine(DataDirectory, ApartName + PanelTime.Now.ToString("yyyyMMdd-HHmmss"));
                    _apart = folder;
                    for (int n = 2; Directory.Exists(_apart); n++)
                        _apart = $"{folder}-{n}";
                }
                Directory.CreateDirectory(_apart);
                string to = System.IO.Path.Combine(_apart, name);
                if (File.Exists(path))
                    File.Move(path, to);
                else
                    Directory.Move(path, to);
                _logger()?.LogWarning("{File} is from an older panel, and panel.db already has its records, so it isn't imported. It's kept in {Folder} for {Days} days",
                    name, System.IO.Path.GetFileName(_apart), (int)KeepCopiesFor.TotalDays);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _logger()?.LogWarning("{File} is from an older panel and isn't imported, but it couldn't be moved out of the way ({Error}); it's tried again at the next start", name, error.Message);
            }
        }
    }

    // The folders of an older panel's files, newest first (Site settings, Status)
    internal List<string> NotImported() => Directory.Exists(DataDirectory)
        ? Directory.GetDirectories(DataDirectory, ApartName + "*").OrderByDescending(f => f, StringComparer.Ordinal).ToList()
        : new();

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

    // A big delete (a cleanup) in chunks of Chunk rows, each its own transaction with a short pause after, so the agents'
    // statuses, sign-ins and pages that write in between wait milliseconds rather than the whole cleanup. key: the table's
    // row key ("rowid", or a WITHOUT ROWID table's primary key columns, "server, at"). How many rows went
    public const int Chunk = 2000;

    public int DeleteInChunks(string table, string key, string where, params (string Name, object? Value)[] parameters)
    {
        int total = 0;
        while (true)
        {
            int gone = 0;
            Write((c, t) => gone = Execute(c, t, $"DELETE FROM {table} WHERE ({key}) IN (SELECT {key} FROM {table} WHERE {where} LIMIT {Chunk})", parameters));
            total += gone;
            if (gone < Chunk)
                return total;
            Thread.Sleep(20);
        }
    }

    // Search: a table keeps a folded copy of the text it's searched by (its find column), lower case in any alphabet, and a
    // search folds what's typed the same way, so SQLite's own instr() finds it with no .NET call per row (its LIKE ignores
    // case in English letters only). The parts are joined with line breaks, which nobody types, so a match can't span two
    public static string Fold(params string?[] parts) => string.Join('\n', parts.Select(p => p ?? "")).ToLowerInvariant();

    // A search through a big log counts up to here and stops: the page says there are more than this many
    public const int CountCap = 10_000;

    // How many rows a query finds, up to CountCap + 1 (more than the cap)
    public static int CountUpTo(SqliteConnection connection, string fromWhere, params (string Name, object? Value)[] parameters) =>
        (int)Scalar<long>(connection, null, $"SELECT COUNT(*) FROM (SELECT 1 {fromWhere} LIMIT {CountCap + 1})", parameters);

    // Rows from before their table kept a folded copy (find = ''): folded in chunks, in rowid order (each chunk reads on from
    // the last, never from the top again), a pause between, so an upgraded panel searches them the new way once it's done
    // (until then a search reads them as before, by LIKE); stopping the panel stops it, and the next start goes on. fold reads
    // the columns asked for, in order. How many were folded
    public int Refold(string table, string columns, Func<SqliteDataReader, string> fold, CancellationToken stop = default)
    {
        int done = 0;
        long after = 0;
        while (true)
        {
            List<(long Id, string Find)> rows = Read(c =>
            {
                using SqliteCommand command = Command(c, null, $"SELECT rowid, {columns} FROM {table} WHERE rowid > @after AND find = '' ORDER BY rowid LIMIT {Chunk}", ("@after", after));
                using SqliteDataReader row = command.ExecuteReader();
                var found = new List<(long, string)>();
                while (row.Read())
                    found.Add((row.GetInt64(0), fold(row)));
                return found;
            });
            if (rows.Count == 0)
                return done;
            Write((c, t) =>
            {
                using SqliteCommand update = Command(c, t, $"UPDATE {table} SET find = @find WHERE rowid = @id AND find = ''", ("@find", ""), ("@id", 0L));
                foreach (var (id, find) in rows)
                {
                    update.Parameters["@find"].Value = find;
                    update.Parameters["@id"].Value = id;
                    update.ExecuteNonQuery();
                }
            });
            done += rows.Count;
            after = rows[^1].Id;
            if (rows.Count < Chunk || stop.IsCancellationRequested)
                return done;
            Thread.Sleep(20);
        }
    }

    // A LIKE pattern that finds the text anywhere, its own % and _ taken as they are (with ESCAPE '\')
    public static string Like(string text) => "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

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

    // A copy of the whole database in a file that isn't there yet, consistent while the panel keeps writing, for Backup.
    // VACUUM INTO writes it once, without the space deletes left behind, and needs no temp folder
    public void CopyTo(string file)
    {
        using SqliteConnection source = Open();
        Execute(source, null, "VACUUM INTO @file", ("@file", file));
    }

    // After a cleanup: gives back the space its deletes freed (otherwise kept for what's written next), so the size Status
    // shows is what's held. Does nothing on a file made before auto_vacuum was set. The moved pages go through panel.db-wal,
    // which SQLite keeps at its largest until it's told to empty it: tried for a second, as a page being read holds it up
    // (the next cleanup empties it then).
    public void Shrink()
    {
        Write((c, t) => Execute(c, t, "PRAGMA incremental_vacuum"));
        Read(c => Execute(c, null, "PRAGMA busy_timeout = 1000; PRAGMA wal_checkpoint(TRUNCATE);"));
    }

    // Lets go of the file (pooled connections keep it open): before a restore replaces it
    public static void Release() => SqliteConnection.ClearAllPools();

    // The same for one data folder's panel.db only: a test's, leaving the files of tests running beside it open
    public static void Release(string dataDirectory)
    {
        using var connection = new SqliteConnection(Pooled(System.IO.Path.Combine(dataDirectory, FileName)));
        SqliteConnection.ClearPool(connection);
    }

    // An old file still to import, or a folder with one in it. Not a file JsonFile set aside as unreadable, nor the .tmp of a
    // save the old panel didn't finish (the file it was replacing is the good one)
    private static bool HasRecords(string path) =>
        File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any(Imports);

    private static bool Imports(string file) =>
        !System.IO.Path.GetFileName(file).Contains(JsonFile.Aside, StringComparison.Ordinal) && !file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    private static bool SetAside(string file) => System.IO.Path.GetFileName(file).Contains(JsonFile.Aside, StringComparison.Ordinal);

    // Whether a store's file, or one in its folder, waits set aside as unreadable
    private static bool HasSetAside(string path) =>
        JsonFile.Unreadable(System.IO.Path.GetDirectoryName(path)!).Any(f => f.File == System.IO.Path.GetFileName(path))
        || Directory.Exists(path) && Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any(SetAside);

    // What's there to import: each file's name, size and time. The same mark at a later start means the same files
    private string Mark(string path)
    {
        IEnumerable<string> files = File.Exists(path) ? new[] { path } : Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(Imports);
        string list = string.Join('\n', files.Select(f => new FileInfo(f)).OrderBy(f => f.FullName, StringComparer.Ordinal)
            .Select(f => $"{System.IO.Path.GetRelativePath(DataDirectory, f.FullName)}|{f.Length}|{f.LastWriteTimeUtc.Ticks}"));
        return "mark:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(list)))[..16];
    }

    // The old file once its records are in: renamed to <name>.imported in one step, so no part of it is ever left to import
    // again, then deleted with the .tmp an unfinished save left. False when it couldn't be renamed: left as it is
    private static bool Remove(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Move(path, path + Imported, overwrite: true);
            else if (Directory.Exists(path))
                Directory.Move(path, path + Imported);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        Sweep(path);
        return true;
    }

    private const string Imported = ".imported";

    // Deletes <name>.imported and <name>.tmp, now or at a later start when something held them open. From a folder, the files
    // set aside as unreadable go back first, where Status lists them
    private static void Sweep(string path)
    {
        string gone = path + Imported;
        try
        {
            if (File.Exists(path + ".tmp"))
                File.Delete(path + ".tmp");
            if (File.Exists(gone))
                File.Delete(gone);
            if (!Directory.Exists(gone))
                return;
            foreach (string kept in Directory.GetFiles(gone, "*", SearchOption.AllDirectories).Where(SetAside))
            {
                string back = System.IO.Path.Combine(path, System.IO.Path.GetRelativePath(gone, kept));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(back)!);
                File.Move(kept, back);
            }
            Directory.Delete(gone, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    // A folder with nothing left to import but the files set aside: its empty folders go
    private static void RemoveEmptyFolders(string path)
    {
        if (!Directory.Exists(path))
            return;
        try
        {
            foreach (string folder in Directory.GetDirectories(path, "*", SearchOption.AllDirectories).OrderByDescending(f => f.Length).Append(path))
                if (!Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
