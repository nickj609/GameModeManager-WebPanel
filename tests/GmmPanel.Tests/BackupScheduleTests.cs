using System.IO.Compression;
using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// Scheduled backups (BackupSchedule.cs): when they're due, that a restart keeps the next run, one at a time, the newest few
// kept, and a folder the panel can't use. The zip itself is a stand-in (Writer): Backup's own tests check what goes in
public sealed class BackupScheduleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(_root, "data");
    private string Mounted => Path.Combine(_root, "mounted");
    private readonly PanelStore _store;

    public BackupScheduleTests()
    {
        _store = new PanelStore(Path.Combine(_root, "data"));
    }

    public void Dispose() => TestFolder.Delete(_root);

    private ScheduledBackups Make(Action<Stream, BackupPlan>? writer = null) =>
        new(_store, new Backup(_store), NullLogger<ScheduledBackups>.Instance) { Writer = writer ?? ((zip, _) => zip.Write([1, 2, 3])) };

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) => new(2027, month, day, hour, minute, 0, TimeSpan.Zero);

    private string[] Zips(string folder) => Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    [Fact]
    public void ItsNextRunIsTheNextTimeInTheZone()
    {
        var plan = new BackupPlan { When = "daily", Time = "04:00" };
        Assert.Equal(Utc(6, 2, 4), ScheduledBackups.NextRun(plan, Utc(6, 1, 12), TimeZoneInfo.Utc));
        Assert.Equal(Utc(6, 1, 4), ScheduledBackups.NextRun(plan, Utc(6, 1, 3, 59), TimeZoneInfo.Utc));
        // 1 June 2027 is a Tuesday: the next Sunday is the 6th, and one on a Sunday at the time waits a week
        plan.When = "weekly";
        Assert.Equal(Utc(6, 6, 4), ScheduledBackups.NextRun(plan, Utc(6, 1, 12), TimeZoneInfo.Utc));
        Assert.Equal(Utc(6, 13, 4), ScheduledBackups.NextRun(plan, Utc(6, 6, 4), TimeZoneInfo.Utc));
        plan.Day = DayOfWeek.Tuesday;
        Assert.Equal(Utc(6, 8, 4), ScheduledBackups.NextRun(plan, Utc(6, 1, 12), TimeZoneInfo.Utc));
        // A zone three hours ahead: 04:00 there is 01:00 UTC
        TimeZoneInfo ahead = TimeZoneInfo.CreateCustomTimeZone("Test/Ahead", TimeSpan.FromHours(3), "Ahead", "Ahead");
        Assert.Equal(Utc(6, 8, 1), ScheduledBackups.NextRun(plan, Utc(6, 1, 12), ahead));
        Assert.Null(ScheduledBackups.NextRun(new BackupPlan(), Utc(6, 1, 12), TimeZoneInfo.Utc));                          // Off
        Assert.Null(ScheduledBackups.NextRun(new BackupPlan { When = "daily", Time = "4am" }, Utc(6, 1, 12), TimeZoneInfo.Utc));
    }

    [Fact]
    public async Task ItRunsOnceWhenDueAndARestartKeepsTheNextRun()
    {
        _store.Change(data => data.Backups = new BackupPlan { When = "daily", Time = "04:00" });
        ScheduledBackups backups = Make();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset due = backups.Next(now)!.Value;
        Assert.True(due > now && due <= now.AddDays(1).AddMinutes(1));

        await backups.TickAsync(due.AddSeconds(-1));   // Not yet
        Assert.Null(backups.Last);

        // The panel was off when it was due: a new one (a restart) still has that time, and runs it once, late
        ScheduledBackups restarted = Make();
        Assert.Equal(due, restarted.Next(due.AddHours(5)));
        await restarted.TickAsync(due.AddHours(5));
        ScheduledBackups.Run run = Assert.IsType<ScheduledBackups.Run>(restarted.Last);
        Assert.True(run.Ok);
        Assert.False(run.Manual);
        Assert.Equal(3, run.Bytes);
        Assert.Equal(new[] { run.File }, Zips(Path.Combine(Data, "backups")));
        DateTimeOffset after = restarted.Next(due.AddHours(5))!.Value;
        Assert.True(after > due.AddHours(5));
        await restarted.TickAsync(due.AddHours(5).AddSeconds(30));   // Done: nothing until the next time
        Assert.Single(restarted.Recent(10));
        Assert.Equal(after, Make().Next(due.AddHours(6)));

        // Off forgets it: the same schedule turned on again days later waits for its next time, not the one it missed
        _store.Change(data => data.Backups.When = "off");
        Assert.Null(restarted.Next(after));
        _store.Change(data => data.Backups.When = "daily");
        Assert.True(restarted.Next(after.AddDays(3)) > after.AddDays(3));
    }

    [Fact]
    public async Task OnlyTheNewestOfItsOwnZipsStay()
    {
        Directory.CreateDirectory(Mounted);
        File.WriteAllText(Path.Combine(Mounted, "notes.zip"), "mine");
        File.WriteAllText(Path.Combine(Mounted, "gmmpanel-backup-old.zip"), "not a name it makes");
        _store.Change(data => data.Backups = new BackupPlan { When = "daily", Folder = Mounted, Keep = 3 });
        ScheduledBackups backups = Make();
        var names = new List<string>();
        for (int i = 0; i < 5; i++)
            names.Add((await backups.RunAsync(manual: true, Utc(6, 1, 12, i)))!.File);
        // Two in the same second: the second is named a second later
        names.Add((await backups.RunAsync(manual: true, Utc(6, 1, 12, 4)))!.File);
        Assert.Equal(6, names.Distinct().Count());
        Assert.Equal(names.TakeLast(3).Append("gmmpanel-backup-old.zip").Append("notes.zip").Order(StringComparer.Ordinal), Zips(Mounted));
        Assert.All(backups.Recent(10), run => Assert.True(run.Manual && run.Ok));
        Assert.Equal(Mounted, backups.FolderOf(backups.Plan));
        Assert.True(backups.Writable!.Value.Ok);
        Assert.False(Directory.Exists(Path.Combine(Data, "backups")));   // The default folder isn't made when another is set
    }

    [Fact]
    public async Task NeverTwoAtOnce()
    {
        using var hold = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        ScheduledBackups backups = Make((zip, _) => { started.Set(); hold.Wait(TimeSpan.FromSeconds(30)); zip.WriteByte(1); });
        Task<ScheduledBackups.Run?> first = backups.RunAsync(manual: true);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30)));
        Assert.True(backups.Running);
        Assert.Null(await backups.RunAsync(manual: false));   // Refused, not queued
        hold.Set();
        Assert.True((await first)!.Ok);
        Assert.False(backups.Running);
        Assert.Single(backups.Recent(10));
    }

    [Fact]
    public async Task AFolderItCantUseIsSaidAndKeepsTheOldZips()
    {
        ScheduledBackups backups = Make();
        Assert.NotNull(backups.FolderProblem("backups"));                              // Not a full path
        Assert.NotNull(backups.FolderProblem(Data));                                   // The data folder goes in each backup
        Assert.NotNull(backups.FolderProblem(Path.Combine(Data, "maps")));
        Assert.Null(backups.FolderProblem(Path.Combine(Data, "backups", "weekly")));   // Under data/backups is fine
        Assert.Null(backups.FolderProblem(Mounted));
        Assert.Null(backups.FolderProblem(""));

        // Not mounted: not made, so a missing share never fills the panel's own disk; the run says why
        _store.Change(data => data.Backups = new BackupPlan { When = "daily", Folder = Mounted });
        Assert.NotNull(backups.Probe(Mounted));
        Assert.False(Directory.Exists(Mounted));
        ScheduledBackups.Run failed = (await backups.RunAsync(manual: false, Utc(6, 1, 4)))!;
        Assert.False(failed.Ok);
        Assert.Equal("That folder isn't there. Mount it first.", failed.Problem);
        Assert.Equal(failed, backups.Last);
        Assert.False(backups.Writable!.Value.Ok);

        // Mounted, with a zip of its own: a failed write leaves no .tmp and deletes nothing
        Directory.CreateDirectory(Mounted);
        Assert.True((await backups.RunAsync(manual: true, Utc(6, 1, 5)))!.Ok);
        string[] before = Zips(Mounted);
        ScheduledBackups broken = Make((_, _) => throw new IOException("Disk full"));
        ScheduledBackups.Run full = (await broken.RunAsync(manual: true, Utc(6, 1, 6)))!;
        Assert.Equal("Disk full", full.Problem);
        Assert.Equal(before, Zips(Mounted));
        Assert.True(backups.Writable!.Value.Ok);

        // The default folder is made when it's missing
        Assert.Null(backups.Probe(backups.DefaultFolder));
        Assert.True(Directory.Exists(Path.Combine(Data, "backups")));
    }

    // panel.json broken by a hand edit, or gone, while the panel goes on with the settings it had: a zip with it couldn't be
    // restored, so the run fails and the last good one stays, even with one kept
    [Fact]
    public async Task ABrokenPanelJsonIsNotBackedUp()
    {
        _store.Change(data => data.Backups = new BackupPlan { When = "daily", Keep = 1 });
        var backups = new ScheduledBackups(_store, new Backup(_store), NullLogger<ScheduledBackups>.Instance);
        string file = Path.Combine(Data, "panel.json"), folder = Path.Combine(Data, "backups"), settings = File.ReadAllText(file);
        ScheduledBackups.Run good = (await backups.RunAsync(manual: false, Utc(6, 1, 4)))!;
        Assert.True(good.Ok, good.Problem);

        File.WriteAllText(file, settings[..^3] + ",");
        ScheduledBackups.Run broken = (await backups.RunAsync(manual: false, Utc(6, 2, 4)))!;
        Assert.Equal((false, "panel.json can't be read."), (broken.Ok, broken.Problem));
        Assert.Equal(broken, backups.Failed);   // In panel admins' bell
        File.Delete(file);
        Assert.False((await backups.RunAsync(manual: false, Utc(6, 3, 4)))!.Ok);
        Assert.Equal(new[] { good.File }, Zips(folder));

        File.WriteAllText(file, settings);
        ScheduledBackups.Run mended = (await backups.RunAsync(manual: false, Utc(6, 4, 4)))!;
        Assert.True(mended.Ok, mended.Problem);
        Assert.Null(backups.Failed);
        Assert.Equal(new[] { mended.File }, Zips(folder));
    }

    [Fact]
    public async Task AScheduledZipIsNeverInABackup()
    {
        _store.Change(data => data.Backups = new BackupPlan { When = "daily" });
        var backup = new Backup(_store);
        var backups = new ScheduledBackups(_store, backup, NullLogger<ScheduledBackups>.Instance);   // The real zip
        ScheduledBackups.Run run = (await backups.RunAsync(manual: true))!;
        Assert.True(run.Ok, run.Problem);
        using var stream = new MemoryStream();
        backup.Write(stream, history: true, media: true, secrets: false);
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Assert.Contains(zip.Entries, entry => entry.FullName == "panel.json");
        Assert.DoesNotContain(zip.Entries, entry => entry.FullName.StartsWith("backups", StringComparison.OrdinalIgnoreCase));
        // The runs stay on this machine: the backup's panel.db has no backups tables
        string copy = Path.Combine(_root, "copy.db");
        zip.GetEntry(PanelDb.FileName)!.ExtractToFile(copy);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={copy};Pooling=False"))
        {
            connection.Open();
            using var tables = connection.CreateCommand();
            tables.CommandText = "SELECT count(*) FROM sqlite_master WHERE name LIKE 'backups%'";
            Assert.Equal(0L, (long)tables.ExecuteScalar()!);
        }
    }
}
