using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Data;

// The panel's settings and records as one zip (Site settings → Backup, panel admins), and back. In it: panel.json, the
// records as panel.db (SQLite's own copy, whole even while the panel writes; never its -wal or -shm), the player history
// and pictures when asked for, the Discord webhook (a secret) only when asked for. Never in it: data/keys (sign-in keys, tied
// to this machine), logs, the dev tokens, who's signed in where (sessions), and the scheduled backups (data/backups and
// their runs: BackupSchedule.cs).
// A restore takes only the files a backup can hold, refuses paths that leave the data folder, a panel.db SQLite can't read
// and one with triggers or views the panel doesn't have, and first saves what's there now as before-restore-<time>.zip (the
// newest 3 are kept). Its panel.db replaces the database whole, except a
// store the backup doesn't hold (the sign-ins, a history left out, one newer than the backup): that is carried over from the
// one here, as a file missing from an old backup was left as it was. Backups from before panel.db (tickets.json,
// audit.jsonl, history/ ...) still restore: their files go back in the data folder, and at the next start each store
// imports its own in place of its rows, then deletes it (PanelDb.Import).
// A restore is checked when it's uploaded and kept as restore-pending.zip; it goes in when the panel next starts, before
// anything reads the data folder (ApplyPending). Done while the panel runs, the stores would write over it. A panel stopped
// halfway through one (a power cut, a killed container) undoes it at the next start (Resume), and says so.
public sealed class Backup
{
    private const long MaxUnpackedBytes = 4L * 1024 * 1024 * 1024;   // Unpacked: far above a real backup with its pictures and videos
    private const string Settings = "panel.json";
    private const string Database = PanelDb.FileName;
    // The stores' files from before panel.db: an old backup's are restored (and imported at the next start), never written
    private static readonly string[] OldFiles = { "tickets.json", "notes.json", "users.json", "loadouts.json", "jobs.json", "audit.jsonl" };
    private const string OldHistory = "history/";
    private static readonly string[] Media = { "branding/", "maps/", "ranks/", "icons/", "backgrounds/" };
    private const string Secret = "discord.json";
    // Player history, and the hall of fame counted from it: left out together, and kept together by a restore of a backup
    // without them. A month's start from the zip with the play time from here would record a month nobody played
    private const string HistoryStore = "history";
    private static readonly string[] HistoryStores = { HistoryStore, "seasons" };
    // Never backed up nor restored: each device's sign-in (its id works as a password for that browser), and the scheduled
    // backups' runs (they name files on this machine). A restore keeps the ones here, so it neither signs anyone out nor
    // brings back a sign-in someone has since ended. The scheduled zips themselves (data/backups) are never in a backup:
    // only the files and folders named here go in
    private static readonly string[] LocalStores = { "sessions", "backups" };
    private const string PendingName = "restore-pending.zip";
    public const long MaxRestoreBytes = 300L * 1024 * 1024;

    private readonly PanelStore _store;

    public Backup(PanelStore store)
    {
        _store = store;
    }

    // Called after each thing a restore does to the data folder, any of which can be the last before a power cut (RestoreTests
    // starts a panel from every one of them)
    internal Action? Did { get; init; }

    // What the last start did with a waiting restore (null: there was none): when, how many files, or why it failed and
    // where the zip was kept. Site settings → Status shows it
    public sealed record Outcome(DateTimeOffset At, int Files, string? Problem, string? Kept);
    public static Outcome? LastRestore { get; private set; }

    public bool Pending => File.Exists(Path.Combine(_store.DataDirectory, PendingName));

    // Why a backup made now couldn't be restored, or null: panel.json goes in as it is on disk, and the panel may be running
    // on the settings it had before an edit broke the file. Asked before "Download backup" and a scheduled run, never for
    // before-restore-<time>.zip: a restore is one way to mend that file
    public string? Problem() => _store.Reads() ? null : T("panel.json can't be read.");

    // "Download backup": straight to the response as it's made, so the first bytes leave at once and nothing waits whole in a
    // temp file (in Docker /tmp is memory). The response takes asynchronous writes only, and the zip's async calls still end
    // each entry with a small synchronous one: those are held and sent with the next (Held)
    public async Task WriteAsync(Stream output, bool history, bool media, bool secrets, CancellationToken cancel = default)
    {
        await using var held = new Held(output);
        await using (ZipArchive zip = await ZipArchive.CreateAsync(held, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancel))
            foreach (var (file, name, level) in Contents(_store.Db, history, media, secrets))
            {
                if (file != null)
                {
                    await zip.CreateEntryFromFileAsync(file, name, level, cancel);
                    continue;
                }
                string copy = CopyDatabase(_store.Db, history);
                try
                {
                    await zip.CreateEntryFromFileAsync(copy, name, level, cancel);
                }
                finally
                {
                    DeleteCopy(copy);
                }
            }
        await held.FlushAsync(cancel);
    }

    // A response for the zip: asynchronous writes go on to it, after any synchronous ones held before them (an entry's last
    // packed bytes and its sizes, a few KB). Were everything written synchronously, the whole zip would wait here, as the
    // old download did; never worse than that
    private sealed class Held(Stream output) : Stream
    {
        private readonly MemoryStream _held = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => _held.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _held.Write(buffer);
        public override void Flush() { }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await SendHeldAsync(cancellationToken);
            await output.WriteAsync(buffer, cancellationToken);
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await SendHeldAsync(cancellationToken);
            await output.FlushAsync(cancellationToken);
        }

        private async Task SendHeldAsync(CancellationToken cancel)
        {
            if (_held.Length == 0)
                return;
            await output.WriteAsync(_held.GetBuffer().AsMemory(0, (int)_held.Length), cancel);
            _held.SetLength(0);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    public void Write(Stream output, bool history, bool media, bool secrets) => Write(output, _store.Db, history, media, secrets);

    private void Write(Stream output, PanelDb db, bool history, bool media, bool secrets)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var (file, name, level) in Contents(db, history, media, secrets))
        {
            if (file != null)
            {
                zip.CreateEntryFromFile(file, name, level);
                continue;
            }
            string copy = CopyDatabase(db, history);
            try
            {
                zip.CreateEntryFromFile(copy, name, level);
            }
            finally
            {
                DeleteCopy(copy);
            }
        }
    }

    // What goes in, in order: each file, its name in the zip and how it's packed. A null file is panel.db, copied as it's
    // added (CopyDatabase). Pictures and videos are packed already, so they go in as they are: packing them again costs
    // the Pi time and saves nothing
    private List<(string? File, string Name, CompressionLevel Level)> Contents(PanelDb db, bool history, bool media, bool secrets)
    {
        var contents = new List<(string?, string, CompressionLevel)>();
        string root = _store.DataDirectory;
        foreach (string file in secrets ? new[] { Settings, Secret } : new[] { Settings })
            if (File.Exists(Path.Combine(root, file)))
                contents.Add((Path.Combine(root, file), file, CompressionLevel.Optimal));
        if (File.Exists(db.Path))
            contents.Add((null, Database, CompressionLevel.Optimal));
        // Old files not in panel.db yet: before-restore-<time>.zip, taken before the stores start, when a restore was waiting
        // over an update. Their store imports them, so they're there only until then
        foreach (string file in OldFiles.Where(f => File.Exists(Path.Combine(root, f))))
            contents.Add((Path.Combine(root, file), file, CompressionLevel.Optimal));
        string oldHistory = Path.Combine(root, OldHistory.TrimEnd('/'));
        if (history && Directory.Exists(oldHistory))
            foreach (string file in Directory.EnumerateFiles(oldHistory, "*", SearchOption.AllDirectories))
                contents.Add((file, Path.GetRelativePath(root, file).Replace('\\', '/'), CompressionLevel.Optimal));
        foreach (string folder in media ? Media : Array.Empty<string>())
        {
            string dir = Path.Combine(root, folder.TrimEnd('/'));
            if (!Directory.Exists(dir))
                continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                contents.Add((file, Path.GetRelativePath(root, file).Replace('\\', '/'), Packed.Contains(Path.GetExtension(file)) ? CompressionLevel.NoCompression : CompressionLevel.Optimal));
        }
        return contents;
    }

    // Files that are compressed already (an SVG is text, so it's packed)
    private static readonly HashSet<string> Packed = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".avif", ".ico", ".mp4", ".webm", ".m4v", ".mov" };

    // panel.db as a copy SQLite makes (the file itself may be mid-write, its last changes still in panel.db-wal), without
    // the stores a backup doesn't hold, as one file beside it: added to the zip, then deleted (DeleteCopy). The dropped
    // tables' space is cut off the end, not by a VACUUM, which would write it all again into the temp folder (in Docker that's
    // memory). No journal of it either: a copy that fails is deleted, and a journal would write all of the history once more
    private static string CopyDatabase(PanelDb db, bool history)
    {
        string copy = $"{db.Path}.backup-{Guid.NewGuid():N}";
        try
        {
            db.CopyTo(copy);
            using SqliteConnection connection = OpenFile(copy);
            Execute(connection, "PRAGMA journal_mode = DELETE;");   // No -wal beside it, in the zip or once unpacked
            Execute(connection, "PRAGMA journal_mode = OFF; PRAGMA synchronous = OFF;");
            // The dropped rows leave with their pages. A file from before auto_vacuum keeps those, so there they're overwritten
            Execute(connection, $"PRAGMA secure_delete = {(Scalar<long>(connection, "PRAGMA auto_vacuum") == 2 ? "FAST" : "ON")}");
            bool dropped = false;
            foreach (string store in history ? LocalStores : LocalStores.Concat(HistoryStores))
                dropped |= Drop(connection, store);
            if (dropped)
                Execute(connection, "PRAGMA incremental_vacuum");
            return copy;
        }
        catch
        {
            DeleteCopy(copy);
            throw;
        }
    }

    private static void DeleteCopy(string copy)
    {
        TryDelete(copy);
        TryDelete(copy + "-journal");
    }

    // A store left out of a backup: its tables (their indexes and triggers go with them) and its row in schema, so a restore
    // sees it isn't there and keeps the one it has
    private static bool Drop(SqliteConnection connection, string store)
    {
        var objects = new List<(string Type, string Name)>();
        using (SqliteCommand list = PanelDb.Command(connection, null,
            "SELECT type, name FROM sqlite_master WHERE type IN ('table', 'view') AND substr(name, 1, length(@store)) = @store ORDER BY type = 'table'",
            ("@store", store)))
        using (SqliteDataReader read = list.ExecuteReader())
            while (read.Read())
                objects.Add((read.GetString(0), read.GetString(1)));
        foreach (var (type, name) in objects)
            Execute(connection, $"DROP {(type == "view" ? "VIEW" : "TABLE")} {Quote(name)}");
        return PanelDb.Execute(connection, null, "DELETE FROM schema WHERE store = @store", ("@store", store)) > 0 || objects.Count > 0;
    }

    // An uploaded backup, checked and kept to go in at the next start (one waiting is replaced). Null when it's waiting;
    // else why not
    public async Task<(string? Problem, int Files)> StageAsync(Stream upload)
    {
        string root = Path.GetFullPath(_store.DataDirectory);
        string pending = Path.Combine(root, PendingName), temp = pending + ".tmp";
        try
        {
            await using (FileStream write = File.Create(temp))
                await upload.CopyToAsync(write);
            string? problem;
            int files;
            using (FileStream read = File.OpenRead(temp))
                (problem, files) = Check(read, root);
            if (problem != null)
                return (problem, 0);
            File.Move(temp, pending, overwrite: true);
            return (null, files);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public bool Cancel()
    {
        string pending = Path.Combine(_store.DataDirectory, PendingName);
        if (!File.Exists(pending))
            return false;
        File.Delete(pending);
        return true;
    }

    // At start (Program.cs), before any store has read the data folder: the waiting restore goes in. What's there now is
    // saved as before-restore-<time>.zip, every file is unpacked beside its place (panel.db checked again and given the
    // stores it doesn't hold), and only then are they swapped in. A failure on the way (a full disk) leaves the data as it
    // was and keeps the zip as restore-failed-<time>.zip; the log and Site settings → Status say why
    public void ApplyPending(ILogger logger)
    {
        string root = Path.GetFullPath(_store.DataDirectory);
        string pending = Path.Combine(root, PendingName);
        Resume(root, logger);
        SweepLeftovers(root);
        if (!File.Exists(pending))
            return;
        string stamp = GmmPanel.Data.PanelTime.Now.ToString("yyyyMMdd-HHmmss");
        // Out of the way first, so it never goes in twice; it's deleted once it's in
        string zipFile = Path.Combine(root, $"restore-failed-{stamp}.zip");
        var underway = new Underway(Path.GetFileName(zipFile), $"before-restore-{stamp}.zip");
        try
        {
            Mark(root, underway);
            Did?.Invoke();
            File.Move(pending, zipFile, overwrite: true);
            Did?.Invoke();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TryDelete(Path.Combine(root, UnderwayName));
            logger.LogError("The backup waiting in {Pending} couldn't be opened, so it's left for the next start: {Error}", PendingName, error.Message);
            return;
        }

        var unpacked = new List<string>();
        string before = Path.Combine(root, underway.Before);
        string database = Path.Combine(root, Database);
        bool saved = false;
        try
        {
            using (FileStream read = File.OpenRead(zipFile))
            using (var zip = new ZipArchive(read, ZipArchiveMode.Read))
            {
                var take = new List<(ZipArchiveEntry Entry, string Path)>();
                if (Entries(zip, root, take) is string problem)
                    throw new InvalidDataException(problem);

                // What's there now, in case the restore was a mistake. Its own PanelDb: the stores' one sets the file up on
                // first use, which must happen to the restored file
                using (FileStream copy = File.Create(before))
                    Write(copy, new PanelDb(root), history: true, media: true, secrets: take.Any(t => t.Entry.FullName == Secret));   // The webhook only if it's about to be replaced
                saved = true;
                Did?.Invoke();

                foreach (var (entry, full) in take)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    unpacked.Add(full);
                    entry.ExtractToFile(full + Unpacked, overwrite: true);
                    if (full == database)
                        PrepareDatabase(full + Unpacked, database);
                    // An SVG from a zip is cleaned as an uploaded one is; one that isn't a drawing is left out
                    if (full.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                    {
                        if (SvgLogo.Clean(File.ReadAllBytes(full + Unpacked)) is not { } clean)
                        {
                            File.Delete(full + Unpacked);
                            unpacked.Remove(full);
                            continue;
                        }
                        File.WriteAllText(full + Unpacked, clean);
                    }
                    Did?.Invoke();
                }
            }
            // The stores whose old files come in read them in place of their rows at this start (PanelDb.Import)
            if (Expect(unpacked.Contains(database) ? database + Unpacked : database, unpacked.Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))))
                Did?.Invoke();
            // Nothing may hold panel.db open while it's replaced (Windows wouldn't let it go, and a pooled connection
            // would keep writing to the old one)
            PanelDb.Release();
            // On the disk before any takes its place: a rename can outlive a power cut that its file's contents didn't
            foreach (string file in unpacked.Select(f => f + Unpacked).Append(before))
                using (var write = new FileStream(file, FileMode.Open, FileAccess.ReadWrite))
                    write.Flush(flushToDisk: true);
            SwapIn(root, underway, unpacked, unpacked.Contains(database) ? Companions.Select(c => database + c).ToList() : new List<string>());
        }
        catch (Exception error)
        {
            // Anything at all: the panel still starts, on the data it had
            foreach (string full in unpacked)
                TryDelete(full + Unpacked);
            foreach (string companion in Companions)
                TryDelete(database + Unpacked + companion);
            if (!saved)
                TryDelete(before);
            TryDelete(Path.Combine(root, UnderwayName));
            LastRestore = new Outcome(DateTimeOffset.UtcNow, 0, error.Message, Path.GetFileName(zipFile));
            logger.LogError("The backup couldn't be restored, so the data is as it was: {Error} The backup is kept as {Kept}", error.Message, Path.GetFileName(zipFile));
            KeepNewest(root);
            return;
        }
        TryDelete(zipFile);
        Did?.Invoke();
        TryDelete(Path.Combine(root, UnderwayName));
        LastRestore = new Outcome(DateTimeOffset.UtcNow, unpacked.Count, null, null);
        logger.LogInformation("Backup restored: {Count} files. What was there before is in {Before}", unpacked.Count, Path.GetFileName(before));
        KeepNewest(root);
    }

    // restore-underway.json, there only while a restore goes in: its zip, the copy of what was there before, and, once
    // everything is unpacked, each file to be swapped (its path in the data folder, whether one was there, whether another
    // takes its place). In: all of them are in their places
    private const string UnderwayName = "restore-underway.json";
    internal sealed record Underway(string Zip, string Before, List<Swap>? Files = null, bool In = false);
    internal sealed record Swap(string File, bool Had, bool New);

    private static void Mark(string root, Underway underway)
    {
        string file = Path.Combine(root, UnderwayName), temp = file + ".tmp";
        using (FileStream write = File.Create(temp))
        {
            JsonSerializer.Serialize(write, underway, PanelJson);
            write.Flush(flushToDisk: true);
        }
        File.Move(temp, file, overwrite: true);
    }

    // The last start was stopped while a restore went in. With every file in its place it's done but for the tidying up;
    // before that it's undone, so the data is as it was and not half of each. The backup is kept, to be tried again: not by
    // itself, as whatever stopped the panel may do so again. One that can't be undone stops this start, rather than let the
    // panel begin on half of it (a missing panel.db would be made new, and empty)
    private static void Resume(string root, ILogger logger)
    {
        string marker = Path.Combine(root, UnderwayName);
        if (!File.Exists(marker))
            return;
        Underway? underway = null;
        try
        {
            using FileStream read = File.OpenRead(marker);
            underway = JsonSerializer.Deserialize<Underway>(read, PanelJson);
        }
        catch (JsonException)
        {
            // Written whole or not at all (Mark), so this isn't ours: nothing to go by
        }
        // Stopped before the zip was even taken: it still waits, and goes in now
        if (underway == null || !File.Exists(Path.Combine(root, underway.Zip)))
        {
            TryDelete(marker);
            return;
        }
        if (underway is { In: true, Files: { } done })
        {
            foreach (Swap file in done)
                TryDelete(Path.Combine(root, file.File) + Replaced);
            TryDelete(Path.Combine(root, underway.Zip));
            LastRestore = new Outcome(DateTimeOffset.UtcNow, done.Count(f => f.New), null, null);
            logger.LogInformation("Backup restored: {Count} files. What was there before is in {Before}", done.Count(f => f.New), underway.Before);
        }
        else
        {
            if (underway.Files is { } files)
                Undo(root, files);
            else
                TryDelete(Path.Combine(root, underway.Before));   // Nothing was swapped yet, and this copy may be cut short
            LastRestore = new Outcome(DateTimeOffset.UtcNow, 0, T("The panel stopped while it went in."), underway.Zip);
            logger.LogError("The panel stopped while a backup was being restored, so the data was put back as it was. The backup is kept as {Kept}", underway.Zip);
        }
        TryDelete(marker);
    }

    // Copies and half-made files of a panel that was stopped before it could delete them, each as big as the whole database
    // or backup. Only at start, when nothing is using them
    private static void SweepLeftovers(string root)
    {
        IEnumerable<string> left = Directory.EnumerateFiles(root).Where(f => Leftover.IsMatch(Path.GetFileName(f)));
        foreach (string folder in Media.Append(OldHistory).Select(f => Path.Combine(root, f.TrimEnd('/'))).Where(Directory.Exists))
            left = left.Concat(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(Unpacked, StringComparison.Ordinal) || f.EndsWith(PictureFile.Unfinished, StringComparison.Ordinal)));
        foreach (string file in left.ToList())
            TryDelete(file);
    }

    private static readonly System.Text.RegularExpressions.Regex Leftover = new(
        @"^(panel\.db\.backup-[0-9a-f]{32}(-journal)?|restore-check-[0-9a-f]{32}\.db(-wal|-shm|-journal)?|restore-(pending\.zip|underway\.json)\.tmp|.+\.restoring(-wal|-shm|-journal)?)\z");

    // Each before-restore-<time>.zip and restore-failed-<time>.zip is a whole backup, so only the newest 3 of each stay (by
    // the time in the name). The one just made is always among them
    internal const int KeptZips = 3;

    private static void KeepNewest(string root)
    {
        foreach (string pattern in new[] { "before-restore-*.zip", "restore-failed-*.zip" })
            foreach (string old in Directory.GetFiles(root, pattern).OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(KeptZips))
                TryDelete(old);
    }

    private const string Unpacked = ".restoring";
    // SQLite's files beside a database: they belong to the one there, never to one put in its place
    private static readonly string[] Companions = { "-wal", "-shm", "-journal" };

    // A backup's panel.db, unpacked beside the one here: checked as at upload, then the sign-ins it may hold (none, from a
    // backup of ours) are dropped, each store it doesn't hold comes over from the one here (its tables, rows and version),
    // and WAL is set as PanelDb keeps it
    private static void PrepareDatabase(string file, string current)
    {
        if (CheckDatabase(file, current) is string problem)
            throw new InvalidDataException(problem);
        using SqliteConnection connection = OpenFile(file);
        foreach (string store in LocalStores)
            Drop(connection, store);
        // One from before 2.7.0 without history still has the hall of fame
        if (File.Exists(current) && Scalar<long>(connection, $"SELECT COUNT(*) FROM schema WHERE store = '{HistoryStore}'") == 0)
            foreach (string store in HistoryStores)
                Drop(connection, store);
        if (File.Exists(current))
            Carry(connection, current);
        Execute(connection, "PRAGMA journal_mode = WAL");
    }

    // Marks the stores that a backup from before panel.db has files for (their names are the files'), in the database they'll
    // start on. Before the swap, so a start after a power cut finds the mark with the files; a restore that's undone leaves
    // marks with no file, which the stores then drop
    private static bool Expect(string database, IEnumerable<string> files)
    {
        var stores = files.Where(f => OldFiles.Contains(f) || f.StartsWith(OldHistory, StringComparison.Ordinal))
            .Select(f => f.StartsWith(OldHistory, StringComparison.Ordinal) ? HistoryStore : Path.GetFileNameWithoutExtension(f)).Distinct().ToList();
        if (stores.Count == 0 || !File.Exists(database))
            return false;
        using SqliteConnection connection = OpenFile(database);
        if (Scalar<long>(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema'") == 0)
            return false;
        foreach (string store in stores)
            PanelDb.Expect(connection, store);
        return true;
    }

    private static void Carry(SqliteConnection connection, string current)
    {
        PanelDb.Execute(connection, null, "ATTACH DATABASE @current AS here", ("@current", current));
        try
        {
            if (Scalar<long>(connection, "SELECT COUNT(*) FROM here.sqlite_master WHERE type = 'table' AND name = 'schema'") == 0)
                return;
            var stores = new List<(string Store, long Version, string? Imported)>();
            using (SqliteCommand list = PanelDb.Command(connection, null,
                "SELECT store, version, imported FROM here.schema h WHERE NOT EXISTS (SELECT 1 FROM main.schema m WHERE m.store = h.store)"))
            using (SqliteDataReader read = list.ExecuteReader())
                while (read.Read())
                    stores.Add((read.GetString(0), read.GetInt64(1), read.IsDBNull(2) ? null : read.GetString(2)));
            if (stores.Count == 0)
                return;
            using SqliteTransaction transaction = connection.BeginTransaction();
            foreach (var (store, version, imported) in stores)
            {
                // As made here: the tables, then their rows, then the indexes, triggers and views on them
                var objects = new List<(string Type, string Name, string Sql)>();
                using (SqliteCommand list = PanelDb.Command(connection, transaction,
                    "SELECT type, name, sql FROM here.sqlite_master WHERE sql IS NOT NULL AND substr(tbl_name, 1, length(@store)) = @store ORDER BY type <> 'table'",
                    ("@store", store)))
                using (SqliteDataReader read = list.ExecuteReader())
                    while (read.Read())
                        objects.Add((read.GetString(0), read.GetString(1), read.GetString(2)));
                foreach (var (type, name, sql) in objects)
                {
                    PanelDb.Execute(connection, transaction, sql);
                    if (type == "table")
                        PanelDb.Execute(connection, transaction, $"INSERT INTO main.{Quote(name)} SELECT * FROM here.{Quote(name)}");
                }
                PanelDb.Execute(connection, transaction, "INSERT INTO main.schema (store, version, imported) VALUES (@store, @version, @imported)",
                    ("@store", store), ("@version", version), ("@imported", imported));
            }
            transaction.Commit();
        }
        finally
        {
            Execute(connection, "DETACH DATABASE here");
        }
    }

    // A backup's panel.db before it goes in: SQLite reads all of it, it's the panel's (it has the schema table), no store in
    // it is newer than the one here, as the panel wouldn't start on that, and it has no trigger or view the database here
    // doesn't have. Those run with the panel's own reads and writes, so one from a zip made by hand (one that deletes each
    // new audit row, say) would act inside the panel; the panel's stores make them only through PanelDb.Ensure, so a backup
    // of ours has the same ones. Null when it's fine; else why not
    private static string? CheckDatabase(string file, string current)
    {
        Dictionary<string, long> theirs;
        HashSet<string> theirObjects;
        try
        {
            using SqliteConnection connection = OpenFile(file);
            if (Scalar<string>(connection, "PRAGMA integrity_check") != "ok"
                || Scalar<long>(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema'") == 0)
                return T("The backup's panel.db can't be read.");
            theirs = Versions(connection);
            theirObjects = TriggersAndViews(connection);
        }
        catch (SqliteException)
        {
            return T("The backup's panel.db can't be read.");
        }
        HashSet<string> ourObjects = new(StringComparer.Ordinal);
        if (File.Exists(current))
            using (SqliteConnection connection = OpenFile(current))
            {
                Dictionary<string, long> ours = Versions(connection);
                if (theirs.Any(t => !LocalStores.Contains(t.Key) && ours.TryGetValue(t.Key, out long version) && t.Value > version))
                    return T("The backup is from a newer panel. Update this panel first.");
                ourObjects = TriggersAndViews(connection);
            }
        if (!theirObjects.IsSubsetOf(ourObjects))
            return T("The backup's panel.db has triggers or views this panel doesn't have. Use a zip from \"Download backup\".");
        return null;
    }

    // A database's triggers and views, each as its type, name, table and SQL
    private static HashSet<string> TriggersAndViews(SqliteConnection connection)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        using SqliteCommand list = PanelDb.Command(connection, null, "SELECT type, name, tbl_name, sql FROM sqlite_master WHERE type IN ('trigger', 'view')");
        using SqliteDataReader read = list.ExecuteReader();
        while (read.Read())
            found.Add(string.Join('\u001f', Enumerable.Range(0, 4).Select(i => read.IsDBNull(i) ? "" : read.GetString(i))));
        return found;
    }

    private static Dictionary<string, long> Versions(SqliteConnection connection)
    {
        var versions = new Dictionary<string, long>();
        using SqliteCommand list = PanelDb.Command(connection, null, "SELECT store, version FROM schema WHERE typeof(store) = 'text' AND typeof(version) = 'integer'");
        using SqliteDataReader read = list.ExecuteReader();
        while (read.Read())
            versions[read.GetString(0)] = read.GetInt64(1);
        return versions;
    }

    // A database file of a backup's, or the one here read beside it: its own connection, not pooled, so it lets go of the
    // file once closed. A backup's file isn't trusted: no functions run from its schema
    private static SqliteConnection OpenFile(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        connection.Open();
        Execute(connection, "PRAGMA trusted_schema = OFF; PRAGMA foreign_keys = OFF; PRAGMA busy_timeout = 10000;");
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql) => PanelDb.Execute(connection, null, sql);

    private static T? Scalar<T>(SqliteConnection connection, string sql) => PanelDb.Scalar<T>(connection, null, sql);

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private const string Replaced = ".replaced";

    // Each unpacked file takes its place. The one it replaces waits as .replaced until all are in, and so do the files that go
    // with no replacement (panel.db's -wal and -shm); if one can't go in, those already swapped go back, so the data is
    // either all restored or as it was. What's to be swapped is written down first, for a start after a power cut (Resume)
    private void SwapIn(string root, Underway underway, List<string> files, List<string> drop)
    {
        List<Swap> swaps = drop.Where(File.Exists).Select(f => new Swap(Path.GetRelativePath(root, f), Had: true, New: false))
            .Concat(files.Select(f => new Swap(Path.GetRelativePath(root, f), File.Exists(f), New: true))).ToList();
        foreach (Swap swap in swaps)
            File.Delete(Path.Combine(root, swap.File) + Replaced);   // One there is an older restore's, never what's replaced now
        Mark(root, underway with { Files = swaps });
        Did?.Invoke();
        try
        {
            foreach (Swap swap in swaps)
                Step(Path.Combine(root, swap.File), swap);
        }
        catch
        {
            try
            {
                Undo(root, swaps);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Left as it is: before-restore-<time>.zip still has it
            }
            throw;
        }
        Mark(root, underway with { Files = swaps, In = true });
        Did?.Invoke();
        foreach (Swap swap in swaps)
        {
            TryDelete(Path.Combine(root, swap.File) + Replaced);
            Did?.Invoke();
        }
    }

    private void Step(string file, Swap swap)
    {
        if (swap.Had)
            File.Move(file, file + Replaced);
        Did?.Invoke();
        if (swap.New)
            File.Move(file + Unpacked, file);
        Did?.Invoke();
    }

    // Back to how it was, from wherever the swap got to: what was replaced goes back over what came in, and what came in
    // where nothing was goes (it's in only once its .restoring is gone). All are tried, then the first that failed is thrown
    private static void Undo(string root, List<Swap> swaps)
    {
        Exception? failed = null;
        foreach (Swap swap in Enumerable.Reverse(swaps))
        {
            string file = Path.Combine(root, swap.File);
            try
            {
                if (swap.Had && File.Exists(file + Replaced))
                    File.Move(file + Replaced, file, overwrite: true);
                else if (!swap.Had && !File.Exists(file + Unpacked))
                    File.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failed ??= error;
            }
        }
        if (failed != null)
            throw new IOException($"A restore the panel was stopped in couldn't be undone: {failed.Message}", failed);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    // The zip's files and where each goes, and how many; or why it isn't a panel backup. Its panel.db is unpacked beside the
    // data to be checked, then deleted
    private static (string? Problem, int Files) Check(Stream input, string root)
    {
        try
        {
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            var take = new List<(ZipArchiveEntry Entry, string Path)>();
            if (Entries(zip, root, take) is string problem)
                return (problem, 0);
            string database = Path.Combine(root, Database);
            if (take.FirstOrDefault(t => t.Path == database).Entry is { } entry)
            {
                string check = Path.Combine(root, $"restore-check-{Guid.NewGuid():N}.db");
                try
                {
                    entry.ExtractToFile(check);
                    if (CheckDatabase(check, database) is string bad)
                        return (bad, 0);
                }
                finally
                {
                    TryDelete(check);
                    foreach (string companion in Companions)
                        TryDelete(check + companion);
                }
            }
            return (null, take.Count);
        }
        catch (InvalidDataException)
        {
            return (T("That isn't a zip file."), 0);
        }
    }

    private static string? Entries(ZipArchive zip, string root, List<(ZipArchiveEntry Entry, string Path)> take)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/'))
                continue;
            string name = entry.FullName.Replace('\\', '/');
            bool allowed = name is Settings or Database or Secret || OldFiles.Contains(name) || Media.Any(m => name.StartsWith(m)) || name.StartsWith(OldHistory);
            string full = Path.GetFullPath(Path.Combine(root, name));
            if (!allowed || !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || name.Contains(".."))
                return F("The backup has a file the panel doesn't restore ({0}). Use a zip from \"Download backup\".", name);
            // A name twice (no backup of ours has that) counts once: the first
            if (seen.Add(full))
                take.Add((entry, full));
        }
        // A zip that unpacks far bigger than any real backup (a "zip bomb") would fill the disk: refused before anything is
        // written. .NET also stops an entry that inflates past the size it declares.
        if (take.Sum(t => t.Entry.Length) > MaxUnpackedBytes)
            return T("The backup unpacks to more than 4 GB. It isn't a panel backup.");
        if (take.FirstOrDefault(t => t.Entry.FullName == Settings).Entry is not { } panel)
            return T("The backup has no panel.json. It isn't a panel backup.");
        // The panel wouldn't start on one it can't read (PanelStore)
        if (!Readable(panel))
            return T("The backup's panel.json can't be read.");
        return null;
    }

    private static bool Readable(ZipArchiveEntry entry)
    {
        try
        {
            using Stream read = entry.Open();
            return JsonSerializer.Deserialize<PanelData>(read, PanelJson) != null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static readonly JsonSerializerOptions PanelJson = new(JsonSerializerDefaults.Web);
}
