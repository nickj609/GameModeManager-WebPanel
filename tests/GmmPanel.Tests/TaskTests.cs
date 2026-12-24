using System.Text.Json;
using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// Tasks: a last run stored as a key and numbers and worded in the viewer's language, an older panel's sentence still read, and
// the clock carrying on past runs it can't do (missed, a kind no longer offered) without stopping
public sealed class TaskTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public void Dispose() => TestFolder.Delete(_dir);

    private static T In<T>(string code, Func<T> work)
    {
        string before = Lang.Current;
        Lang.Current = code;
        try { return work(); }
        finally { Lang.Current = before; }
    }

    [Fact]
    public void ResultsAreStoredAsKeysAndWordedWhenShown()
    {
        var results = new List<TaskRunner.ServerResult>
        {
            new("Surf", true, false, "Done."), new("Retakes", true, true, "Skipped. Nobody on."), new("Arena", false, false, "That server is offline.")
        };
        string stored = TaskResult.From(results).ToStored();
        Assert.StartsWith("{", stored);
        Assert.DoesNotContain("done", stored);   // No sentence: the key and the counts

        TaskResult read = TaskResult.Read(stored);
        Assert.Equal((1, 3, 1), (read.Ok, read.All, read.Skipped));
        Assert.Equal(("warn", "1 of 3 done"), In("en", read.Status));
        Assert.Equal(("warn", "1 von 3 erledigt"), In("de", read.Status));
        string hover = In("en", read.Describe);
        Assert.Contains("1 server skipped, nobody on.", hover);
        Assert.Contains("Arena failed.", hover);
        Assert.Contains("1 Server übersprungen", In("de", read.Describe));
        Assert.Equal("Übersprungen. Niemand online.", In("de", () => Lang.T("Skipped. Nobody on.")));

        Assert.Equal("ok", TaskResult.Read(TaskResult.From(new() { new("Surf", true, false, "") }).ToStored()).Status().Css);
        Assert.Equal("bad", TaskResult.Read(TaskResult.From(new() { new("Surf", false, false, "No") }).ToStored()).Status().Css);
        Assert.Equal(("off", "Scheduled"), In("en", TaskResult.Read("").Status));
        Assert.True(TaskResult.Read(TaskResult.MissedAt(DateTimeOffset.UtcNow).ToStored()).IsMissed);
        Assert.Equal(("bad", "Verpasst"), In("de", TaskResult.Read(TaskResult.MissedAt(DateTimeOffset.UtcNow).ToStored()).Status));
    }

    // What an older panel stored: its status still shows, and its sentence is the hover text
    [Theory]
    [InlineData("2 of 2 done", "ok")]
    [InlineData("1 of 2 done, 1 skipped (nobody on)", "warn")]
    [InlineData("0 of 1 done. Surf failed. Offline", "bad")]
    [InlineData("Missed at 3 Dec 04:00: the panel wasn't running.", "bad")]
    [InlineData("It failed. See the panel's log.", "bad")]
    public void OlderSentencesStillRead(string stored, string css)
    {
        TaskResult read = TaskResult.Read(stored);
        Assert.Equal(css, read.Status().Css);
        Assert.Equal(stored, read.Describe());
    }

    [Fact]
    public async Task TheClockRecordsRunsItCantDoAndCarriesOn()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        // Due an hour ago (the panel was off), and due now with a kind this panel doesn't offer (an old backup's jobs.json)
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "jobs.json"), JsonSerializer.Serialize(new[]
        {
            new Jobs.Job { Id = "missed", Kind = "restart", When = "every", Every = 30, Created = now.AddDays(-1), Next = now.AddHours(-1) },
            new Jobs.Job { Id = "gone", Kind = "no-such-kind", When = "every", Every = 30, Created = now.AddDays(-1), Next = now.AddSeconds(-5) }
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var store = new PanelStore(_dir);
        var jobs = new Jobs(store, NullLogger<Jobs>.Instance);

        // Neither needs a server, so no runner
        var clock = new JobClock(jobs, runner: null!, store, NullLogger<JobClock>.Instance);
        await clock.TickAsync(now, CancellationToken.None);

        Jobs.Job missed = jobs.Find("missed")!, gone = jobs.Find("gone")!;
        Assert.Equal(TaskResult.Missed, TaskResult.Read(missed.LastResult).Key);
        Assert.Null(missed.LastRun);   // A missed run isn't a run
        Assert.Equal(TaskResult.Gone, TaskResult.Read(gone.LastResult).Key);
        Assert.True(missed.Next > now && gone.Next > now);   // Both wait for their next time
        await clock.TickAsync(now.AddSeconds(15), CancellationToken.None);   // Nothing due: nothing changes
        Assert.Equal(missed.LastResult, jobs.Find("missed")!.LastResult);
    }
}
