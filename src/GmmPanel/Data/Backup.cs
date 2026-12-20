using System.IO.Compression;
using System.Text.Json;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Data;

// The panel's settings and records as one zip (Panel page, panel admins), and back. Never in it: data/keys (sign-in keys,
// tied to this Windows account), logs, the dev tokens. The Discord webhook (a secret) only when asked for. A restore takes
// only the files a backup can hold, refuses paths that leave the data folder, and first saves what's there now as
// before-restore-<time>.zip.
// A restore is checked when it's uploaded and kept as restore-pending.zip; it goes in when the panel next starts, before
// anything reads the data folder (ApplyPending). Done while the panel runs, the stores would write the old data they hold
// in memory back over it.
public sealed class Backup
{
    private const long MaxUnpackedBytes = 4L * 1024 * 1024 * 1024;   // Unpacked: far above a real backup with its pictures and videos
    private static readonly string[] Files = { "panel.json", "tickets.json", "notes.json", "users.json", "loadouts.json", "jobs.json", "audit.jsonl" };
    private static readonly string[] Media = { "branding/", "maps/", "ranks/", "backgrounds/" };
    private const string History = "history/";
    private const string Secret = "discord.json";
    private const string PendingName = "restore-pending.zip";
    public const long MaxRestoreBytes = 300L * 1024 * 1024;

    private readonly PanelStore _store;

    public Backup(PanelStore store)
    {
        _store = store;
    }

    // What the last start did with a waiting restore (null: there was none): when, how many files, or why it failed and
    // where the zip was kept. Site settings → Status shows it
    public sealed record Outcome(DateTimeOffset At, int Files, string? Problem, string? Kept);
    public static Outcome? LastRestore { get; private set; }

    public bool Pending => File.Exists(Path.Combine(_store.DataDirectory, PendingName));

    public void Write(Stream output, bool history, bool media, bool secrets)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        string root = _store.DataDirectory;
        foreach (string file in Files.Concat(secrets ? new[] { Secret } : Array.Empty<string>()))
            if (File.Exists(Path.Combine(root, file)))
                zip.CreateEntryFromFile(Path.Combine(root, file), file, CompressionLevel.Optimal);
        foreach (string folder in (media ? Media : Array.Empty<string>()).Concat(history ? new[] { History } : Array.Empty<string>()))
        {
            string dir = Path.Combine(root, folder.TrimEnd('/'));
            if (!Directory.Exists(dir))
                continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                zip.CreateEntryFromFile(file, Path.GetRelativePath(root, file).Replace('\\', '/'), CompressionLevel.Optimal);
        }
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
    // saved as before-restore-<time>.zip, every file is unpacked beside its place, and only then are they swapped in. A
    // failure on the way (a full disk) leaves the data as it was and keeps the zip as restore-failed-<time>.zip; the log and
    // Site settings → Status say why
    public void ApplyPending(ILogger logger)
    {
        string root = Path.GetFullPath(_store.DataDirectory);
        string pending = Path.Combine(root, PendingName);
        if (!File.Exists(pending))
            return;
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        // Out of the way first, so it never goes in twice; it's deleted once it's in
        string zipFile = Path.Combine(root, $"restore-failed-{stamp}.zip");
        try
        {
            File.Move(pending, zipFile, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogError("The backup waiting in {Pending} couldn't be opened, so it's left for the next start: {Error}", PendingName, error.Message);
            return;
        }

        var unpacked = new List<string>();
        string before = Path.Combine(root, $"before-restore-{stamp}.zip");
        bool saved = false;
        try
        {
            using (FileStream read = File.OpenRead(zipFile))
            using (var zip = new ZipArchive(read, ZipArchiveMode.Read))
            {
                var take = new List<(ZipArchiveEntry Entry, string Path)>();
                if (Entries(zip, root, take) is string problem)
                    throw new InvalidDataException(problem);

                // What's there now, in case the restore was a mistake
                using (FileStream copy = File.Create(before))
                    Write(copy, history: true, media: true, secrets: take.Any(t => t.Entry.FullName == Secret));   // The webhook only if it's about to be replaced
                saved = true;

                foreach (var (entry, full) in take)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    unpacked.Add(full);
                    entry.ExtractToFile(full + Unpacked, overwrite: true);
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
                }
            }
            SwapIn(unpacked);
        }
        catch (Exception error)
        {
            // Anything at all: the panel still starts, on the data it had
            foreach (string full in unpacked)
                TryDelete(full + Unpacked);
            if (!saved)
                TryDelete(before);
            LastRestore = new Outcome(DateTimeOffset.UtcNow, 0, error.Message, Path.GetFileName(zipFile));
            logger.LogError("The backup couldn't be restored, so the data is as it was: {Error} The backup is kept as {Kept}", error.Message, Path.GetFileName(zipFile));
            return;
        }
        TryDelete(zipFile);
        LastRestore = new Outcome(DateTimeOffset.UtcNow, unpacked.Count, null, null);
        logger.LogInformation("Backup restored: {Count} files. What was there before is in {Before}", unpacked.Count, Path.GetFileName(before));
    }

    private const string Unpacked = ".restoring";

    // Each unpacked file takes its place. The one it replaces waits as .old until all are in; if one can't go in, those
    // already swapped go back, so the data is either all restored or as it was
    private static void SwapIn(List<string> files)
    {
        var done = new List<(string File, bool Had)>();
        try
        {
            foreach (string file in files)
            {
                bool had = File.Exists(file);
                if (had)
                    File.Move(file, file + ".old", overwrite: true);
                done.Add((file, had));
                File.Move(file + Unpacked, file);
            }
        }
        catch
        {
            foreach (var (file, had) in Enumerable.Reverse(done))
            {
                try
                {
                    if (File.Exists(file))
                        File.Delete(file);
                    if (had)
                        File.Move(file + ".old", file);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Left as it is: before-restore-<time>.zip still has it
                }
            }
            throw;
        }
        foreach (var (file, had) in done)
            if (had)
                TryDelete(file + ".old");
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

    // The zip's files and where each goes, and how many; or why it isn't a panel backup
    private static (string? Problem, int Files) Check(Stream input, string root)
    {
        try
        {
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            var take = new List<(ZipArchiveEntry Entry, string Path)>();
            return Entries(zip, root, take) is string problem ? (problem, 0) : (null, take.Count);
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
            bool allowed = Files.Contains(name) || name == Secret || Media.Any(m => name.StartsWith(m)) || name.StartsWith(History);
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
            return T("The backup unpacks to more than 4 GB: it isn't a panel backup.");
        if (take.FirstOrDefault(t => t.Entry.FullName == "panel.json").Entry is not { } panel)
            return T("The backup has no panel.json: it isn't a panel backup.");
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
