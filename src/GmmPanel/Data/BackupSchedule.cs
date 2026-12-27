using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Data;

// Scheduled backups (Site settings → Backup, panel.json "backups"): the same zip as "Download backup", every day or every
// week at a time in the panel's time zone (PanelTime), written to data/backups or to a folder the owner names (a mounted
// one: it must exist already, so an unmounted share never fills the panel's own disk). The newest Keep of the zips it made
// stay; a zip of any other name there is never touched.
public sealed class BackupPlan
{
    public string When { get; set; } = "off";              // off, daily or weekly
    public string Time { get; set; } = "04:00";            // HH:mm, the panel's time zone
    public DayOfWeek Day { get; set; } = DayOfWeek.Sunday;  // weekly
    public string Folder { get; set; } = "";               // "" = data/backups; else a full path
    public int Keep { get; set; } = 7;                     // The newest this many scheduled zips stay
    public bool History { get; set; } = true;              // What goes in, as the download's ticks
    public bool Media { get; set; } = true;
    public bool Secrets { get; set; }                      // The Discord webhook

    public static readonly string[] Whens = { "off", "daily", "weekly" };
    public const int MaxKeep = 90;
}

// Runs them and keeps what happened, in panel.db's backups tables: each run (when, the file, its size, or why it failed; the
// newest Runs kept) and when the next is due, with the schedule it was worked out for, so a restart neither forgets a
// run nor makes one twice. A run due while the panel was off goes as soon as it's back; a changed schedule or time zone
// works out its next run from then. One at a time: a run asked for while one goes is refused. Machine-local, like the
// sign-ins: never in a backup, and a restore keeps the ones here (Backup.LocalStores).
public sealed class ScheduledBackups
{
    public const string Folder = "backups";
    private const int Runs = 30;
    private static readonly Regex Ours = new(@"^gmmpanel-backup-\d{4}-\d{2}-\d{2}-\d{6}\.zip$", RegexOptions.CultureInvariant);
    private static readonly Regex Unfinished = new(@"^gmmpanel-backup-\d{4}-\d{2}-\d{2}-\d{6}\.zip\.tmp$", RegexOptions.CultureInvariant);

    private readonly PanelStore _store;
    private readonly Backup _backup;
    private readonly ILogger<ScheduledBackups> _logger;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly object _lock = new();
    private (string Plan, DateTimeOffset? Next)? _due;
    private (string Folder, string? Problem)? _writable;

    public ScheduledBackups(PanelStore store, Backup backup, ILogger<ScheduledBackups> logger)
    {
        _store = store;
        _backup = backup;
        _logger = logger;
        store.Db.Ensure("backups", """
            CREATE TABLE backups (id INTEGER PRIMARY KEY, at INTEGER NOT NULL, ok INTEGER NOT NULL, manual INTEGER NOT NULL, file TEXT NOT NULL, bytes INTEGER NOT NULL, problem TEXT NOT NULL);
            CREATE TABLE backups_next (id INTEGER PRIMARY KEY CHECK (id = 1), plan TEXT NOT NULL, next INTEGER);
            """);
        _due = store.Db.Read(c =>
        {
            using SqliteCommand read = PanelDb.Command(c, null, "SELECT plan, next FROM backups_next WHERE id = 1");
            using SqliteDataReader row = read.ExecuteReader();
            return row.Read() ? (row.GetString(0), row.IsDBNull(1) ? null : DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(1))) : ((string, DateTimeOffset?)?)null;
        });
    }

    // In place of the zip, for tests: what a run writes
    internal Action<Stream, BackupPlan>? Writer { get; set; }

    public sealed record Run(DateTimeOffset At, bool Ok, bool Manual, string File, long Bytes, string Problem);

    public BackupPlan Plan => _store.Current.Backups;

    public string DefaultFolder => Path.Combine(_store.DataDirectory, Folder);

    public string FolderOf(BackupPlan plan) => plan.Folder.Length > 0 ? plan.Folder : DefaultFolder;

    public bool Running => _one.CurrentCount == 0;

    // Why the panel can't keep backups there, or null: a full path, outside the data folder (whose pictures go in each backup)
    // except data/backups itself. Translated, as the request asks; a run keeps it in English
    public string? FolderProblem(string folder)
    {
        if (folder.Length == 0)
            return null;
        if (!Path.IsPathFullyQualified(folder))
            return T("Use a full path, like /backups or D:\\Backups.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        bool Inside(string parent)
        {
            parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
            return full.Equals(parent, StringComparison.OrdinalIgnoreCase) || full.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        return Inside(_store.DataDirectory) && !Inside(DefaultFolder) ? T("Pick a folder outside the data folder, or leave it empty.") : null;
    }

    // Whether the panel can write there now: data/backups is made when it's missing, the owner's folder must be there
    // already. Null when it can; else why not (the system's own words). Remembered for the page (Writable)
    public string? Probe(string folder)
    {
        string? problem = null;
        try
        {
            if (folder == DefaultFolder)
                Directory.CreateDirectory(folder);
            else if (!Directory.Exists(folder))
                problem = English(() => T("That folder isn't there. Mount it first."));
            if (problem == null)
            {
                string test = Path.Combine(folder, $".gmmpanel-write-{Guid.NewGuid():N}.tmp");
                File.WriteAllBytes(test, [1]);
                File.Delete(test);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            problem = error.Message;
        }
        lock (_lock)
            _writable = (folder, problem);
        return problem;
    }

    // The last check of the folder the plan names: null when it hasn't been checked since the panel started
    public (bool Ok, string? Problem)? Writable
    {
        get
        {
            lock (_lock)
                return _writable is { } known && known.Folder == FolderOf(Plan) ? (known.Problem == null, known.Problem) : null;
        }
    }

    public Run? Last => Recent(1).FirstOrDefault() is var kept && _unsaved is { } run && run.At >= (kept?.At ?? default) ? run : kept;
    private Run? _unsaved;   // The last one, when panel.db couldn't take it: the full disk that failed it, most likely

    // The last one when it failed, while backups are scheduled: panel admins are told in their bell until one works
    public Run? Failed => Plan.When != "off" && Last is { Ok: false } run ? run : null;

    public List<Run> Recent(int count) => _store.Db.Read(c =>
    {
        using SqliteCommand read = PanelDb.Command(c, null, "SELECT at, ok, manual, file, bytes, problem FROM backups ORDER BY at DESC, id DESC LIMIT @count", ("@count", count));
        using SqliteDataReader row = read.ExecuteReader();
        var runs = new List<Run>();
        while (row.Read())
            runs.Add(new Run(DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(0)), row.GetInt64(1) != 0, row.GetInt64(2) != 0, row.GetString(3), row.GetInt64(4), row.GetString(5)));
        return runs;
    });

    // When it runs next, in the panel's time zone: null when the schedule is off
    public static DateTimeOffset? NextRun(BackupPlan plan, DateTimeOffset after, TimeZoneInfo zone) => plan.When switch
    {
        "daily" => Jobs.NextRun(new Jobs.Job { When = "daily", Time = plan.Time }, after, zone),
        "weekly" => Jobs.NextRun(new Jobs.Job { When = "daily", Time = plan.Time, Days = new() { plan.Day } }, after, zone),
        _ => null
    };

    // The schedule a next run was worked out for: when it changes (or the panel's time zone does), the next run is worked out
    // again from now
    private static string Signature(BackupPlan plan, TimeZoneInfo zone) => $"{plan.When}|{plan.Time}|{(int)plan.Day}|{zone.Id}";

    // When the next scheduled run is due: kept as it was worked out, even when that's past (the panel was off: it goes now)
    public DateTimeOffset? Next(DateTimeOffset now)
    {
        BackupPlan plan = Plan;
        TimeZoneInfo zone = PanelTime.Zone;
        // Off forgets the next run, so turning the same schedule on again later doesn't run at once for the time it missed
        string signature = plan.When is "daily" or "weekly" ? Signature(plan, zone) : "off";
        lock (_lock)
        {
            if (_due is { } due && due.Plan == signature)
                return due.Next;
            return Due(signature, signature == "off" ? null : NextRun(plan, now, zone));
        }
    }

    // Under _lock: kept in memory and in panel.db
    private DateTimeOffset? Due(string signature, DateTimeOffset? next)
    {
        _due = (signature, next);
        _store.Db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO backups_next (id, plan, next) VALUES (1, @plan, @next) ON CONFLICT (id) DO UPDATE SET plan = @plan, next = @next",
            ("@plan", signature), ("@next", next?.ToUnixTimeMilliseconds())));
        return next;
    }

    // The clock: the scheduled run, once it's due
    internal async Task TickAsync(DateTimeOffset now)
    {
        if (Next(now) is { } due && due <= now)
            await RunAsync(manual: false, now);
    }

    // One backup now, unless one is running (null). Logged and kept, whatever happens; never throws. Any run once the
    // scheduled one is due counts as it, so a "Back up now" just then isn't followed by another
    public async Task<Run?> RunAsync(bool manual, DateTimeOffset? at = null)
    {
        if (!await _one.WaitAsync(0))
            return null;
        try
        {
            DateTimeOffset started = at ?? DateTimeOffset.UtcNow;
            Run run = await Task.Run(() => Make(manual, started));
            // The next run first (kept in memory even when panel.db can't take it), so a failure isn't tried every 30 seconds:
            // it's logged, kept, and the schedule waits for its next time
            try
            {
                if (Next(started) is { } due && due <= started)
                    lock (_lock)
                        Due(Signature(Plan, PanelTime.Zone), NextRun(Plan, started, PanelTime.Zone));
                Keep(run);
                _unsaved = null;
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
            {
                _unsaved = run;
                _logger.LogWarning("Backup: its result couldn't be saved ({Error})", error.Message);
            }
            if (run.Ok)
                _logger.LogInformation("Backup{Manual}: {File} ({Bytes} bytes) in {Folder}", manual ? " (asked for)" : "", run.File, run.Bytes, FolderOf(Plan));
            else
                _logger.LogWarning("Backup{Manual} failed: {Problem}", manual ? " (asked for)" : "", run.Problem);
            return run;
        }
        finally
        {
            _one.Release();
        }
    }

    // The zip, written beside its place as .tmp and renamed once whole, so a folder never holds half of one; then the oldest
    // past Keep go. What it says is in English, as it's kept for every viewer (the page translates the panel's own words)
    private Run Make(bool manual, DateTimeOffset started)
    {
        BackupPlan plan = Plan;
        string folder = FolderOf(plan);
        string name = "", file = "", temp = "";
        try
        {
            if (English(() => FolderProblem(plan.Folder) ?? "") is { Length: > 0 } bad)
                return new Run(started, false, manual, "", 0, bad);
            if (Probe(folder) is string unwritable)
                return new Run(started, false, manual, "", 0, unwritable);
            // One that couldn't be restored would push out the last good one
            if (English(() => _backup.Problem() ?? "") is { Length: > 0 } broken)
                return new Run(started, false, manual, "", 0, broken);
            Sweep(folder);
            // Named by the panel's clock, to the second; a second later when that name is taken (two runs in one second)
            for (DateTimeOffset stamp = started; name.Length == 0 || File.Exists(file) || File.Exists(temp); stamp = stamp.AddSeconds(1))
            {
                name = $"gmmpanel-backup-{PanelTime.Local(stamp).ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}.zip";
                file = Path.Combine(folder, name);
                temp = file + ".tmp";
            }
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (Writer is { } writer)
                    writer(output, plan);
                else
                    _backup.Write(output, plan.History, plan.Media, plan.Secrets);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, file);
            long bytes = new FileInfo(file).Length;
            Rotate(folder, Math.Clamp(plan.Keep, 1, BackupPlan.MaxKeep));
            return new Run(started, true, manual, name, bytes, "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            if (temp.Length > 0)
                TryDelete(temp);
            return new Run(started, false, manual, "", 0, error.Message);
        }
    }

    // The newest keep of the zips the schedule made stay (by when each was finished, then by name); nothing else is touched
    internal static void Rotate(string folder, int keep)
    {
        var ours = new DirectoryInfo(folder).EnumerateFiles("gmmpanel-backup-*.zip").Where(f => Ours.IsMatch(f.Name))
            .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal).Skip(keep);
        foreach (FileInfo old in ours)
            TryDelete(old.FullName);
    }

    // A run the panel didn't finish (it stopped, or the disk filled) leaves a .tmp: gone before the next, once it's an hour old
    private static void Sweep(string folder)
    {
        foreach (FileInfo left in new DirectoryInfo(folder).EnumerateFiles("gmmpanel-backup-*.zip.tmp").Where(f => Unfinished.IsMatch(f.Name)))
            if (left.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))
                TryDelete(left.FullName);
    }

    private void Keep(Run run) => _store.Db.Write((c, t) =>
    {
        PanelDb.Execute(c, t, "INSERT INTO backups (at, ok, manual, file, bytes, problem) VALUES (@at, @ok, @manual, @file, @bytes, @problem)",
            ("@at", run.At.ToUnixTimeMilliseconds()), ("@ok", run.Ok), ("@manual", run.Manual), ("@file", run.File), ("@bytes", run.Bytes), ("@problem", run.Problem));
        PanelDb.Execute(c, t, $"DELETE FROM backups WHERE id NOT IN (SELECT id FROM backups ORDER BY at DESC, id DESC LIMIT {Runs})");
    });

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
}

// The schedule's clock: a minute after the panel starts (the folder is checked then, for the page), then every 30 seconds.
// Nothing a run throws stops it
public sealed class BackupClock : BackgroundService
{
    private readonly ScheduledBackups _backups;
    private readonly ILogger<BackupClock> _logger;

    public BackupClock(ScheduledBackups backups, ILogger<BackupClock> logger)
    {
        _backups = backups;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stop);
            if (_backups.Plan.When != "off" || _backups.Plan.Folder.Length > 0)
                await Task.Run(() => _backups.Probe(_backups.FolderOf(_backups.Plan)), stop);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            do
            {
                try
                {
                    await _backups.TickAsync(DateTimeOffset.UtcNow);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    _logger.LogWarning(error, "The backup schedule couldn't be checked");
                }
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException)
        {
        }
    }
}
