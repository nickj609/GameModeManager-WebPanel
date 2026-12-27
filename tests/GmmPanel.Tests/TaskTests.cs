using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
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

    // A task keeps the rotation's key and value and the setting's two names, so each reader gets their own words; the audit's
    // copy is in English, and one an older panel saved still shows its sentence
    [Fact]
    public void WhatATaskSetsIsWordedWhenShown()
    {
        var rotation = TaskKinds.Find("rotation")!;
        var fields = new Dictionary<string, string> { ["rotation"] = "maps|true", ["save"] = "true" };
        Assert.Equal("Map rotation set to On (saved in GameModeManager.json)", In("en", () => TaskKinds.Value(rotation, fields)));
        Assert.Equal("Kartenrotation → Ein (in GameModeManager.json gespeichert)", In("de", () => TaskKinds.Value(rotation, fields)));
        Assert.StartsWith("Map rotation set to On", In("de", () => TaskKinds.Describe(rotation, fields)));
        Assert.Equal("Change mode every set to 3 maps", In("en", () => TaskKinds.Value(rotation, new() { ["rotation"] = "interval|3" })));

        var value = TaskKinds.Find("value")!;
        Assert.Equal("Gravity → 400", In("de", () => TaskKinds.Value(value, new() { ["pick"] = "sv_gravity|400", ["pickOf"] = "Gravity", ["pickTo"] = "400" })));
        Assert.Equal("Gravity set to 400", In("de", () => TaskKinds.Value(value, new() { ["pick"] = "sv_gravity|400", ["pickLabel"] = "Gravity set to 400" })));
    }

    [Fact]
    public void WhatATaskLacksIsSaidInThePagesLanguage()
    {
        Assert.Equal("Choose a mode.", In("en", () => TaskKinds.Problem(TaskKinds.Find("mode")!, new())));
        Assert.Equal("Wähle einen Modus.", In("de", () => TaskKinds.Problem(TaskKinds.Find("mode")!, new())));
        Assert.Equal("Schreibe die Nachricht.", In("de", () => TaskKinds.Problem(TaskKinds.Find("say")!, new())));
        Assert.Equal("Wähle Ein oder Aus.", In("de", () => TaskKinds.Problem(TaskKinds.Find("setting")!, new() { ["setting"] = "x", ["on"] = "maybe" })));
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

    // A task on a server that has hung, and one due a minute after it: that one runs on time. The first ends at its deadline,
    // isn't started a second time while it still waits, and is cut short when the panel stops
    [Fact]
    public async Task AHungServerDelaysNoOtherTask()
    {
        var time = new FakeTime();
        DateTimeOffset now = time.GetUtcNow();
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), """{"admins":[{"steamId":"76561198000000000"}],"servers":[{"name":"Hung"},{"name":"Surf"}]}""");
        File.WriteAllText(Path.Combine(_dir, "jobs.json"), JsonSerializer.Serialize(new[] { ("slow", "Hung", 10), ("prompt", "Surf", 70) }.Select(j => new Jobs.Job
        {
            Id = j.Item1, Kind = "restart", Servers = new() { j.Item2 }, When = "every", Every = 1, BySteamId = "76561198000000000", Created = now, Next = now.AddSeconds(j.Item3)
        }), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var store = new PanelStore(_dir);
        var registry = new AgentRegistry();
        var hung = new FakeServer(registry, "Hung") { Hung = true };
        var surf = new FakeServer(registry, "Surf");
        var vips = new Vips(registry, store);
        using var history = new History(store, NullLogger<History>.Instance);
        var notices = new Notices(store, new PublicData(registry), new Tickets(store, NullLogger<Tickets>.Instance), vips, new Ranks(registry, store, new UserPrefs(store, NullLogger<UserPrefs>.Instance)), new Stores(registry, history), NullLogger<Notices>.Instance);
        using var http = new HttpClient();
        var commands = new CommandService(registry, new AuditLog(store, NullLogger<AuditLog>.Instance), new AccessService(registry, new MemoryCache(new MemoryCacheOptions()), vips),
            new Discord(store, http, NullLogger<Discord>.Instance, new ServiceCollection().BuildServiceProvider()), notices, vips);
        var jobs = new Jobs(store, NullLogger<Jobs>.Instance);
        var clock = new JobClock(jobs, new TaskRunner(commands, registry, store), store, NullLogger<JobClock>.Instance, time: time);

        await clock.StartAsync(CancellationToken.None);
        await UntilAsync(() => time.Waiting == 1);                   // The clock ticks
        time.Advance(TimeSpan.FromSeconds(15));
        await UntilAsync(() => hung.Asked("restart_match") == 1 && time.Waiting == 2);   // Sent, and its deadline runs
        for (int i = 0; i < 4; i++)
        {
            time.Advance(TimeSpan.FromSeconds(15));
            await Task.Delay(10);
        }
        await UntilAsync(() => jobs.Find("prompt")!.LastRun != null);
        Assert.Equal(1, surf.Asked("restart_match"));
        Assert.Null(jobs.Find("slow")!.LastRun);

        for (int i = 0; i < 12; i++)
        {
            time.Advance(TimeSpan.FromSeconds(15));
            await Task.Delay(10);
        }
        await UntilAsync(() => jobs.Find("slow")!.LastRun != null);
        Assert.Equal(TaskResult.TimedOut, TaskResult.Read(jobs.Find("slow")!.LastResult).Key);
        Assert.Equal(1, hung.Asked("restart_match"));   // Due every minute, but it's still waiting for the first
        hung.Release();
        await clock.StopAsync(CancellationToken.None);
        Assert.True(clock.ExecuteTask!.IsCompletedSuccessfully);
    }

    // A run that can't be written down (a full disk) still ran: it waits for its next time rather than run every 15 seconds
    [Fact]
    public void ARunThatCantBeSavedIsntRunAgain()
    {
        var store = new PanelStore(_dir);
        var jobs = new Jobs(store, NullLogger<Jobs>.Instance);
        jobs.Add(new Jobs.Job { Kind = "restart", When = "every", Every = 30 });
        Jobs.Job job = Assert.Single(jobs.List());
        store.Db.Write((c, t) => PanelDb.Execute(c, t, "DROP TABLE jobs"));
        Assert.ThrowsAny<Exception>(() => jobs.Ran(job.Id, job.Next!.Value, "{}", missed: false));
        Assert.Empty(jobs.Due(job.Next!.Value.AddMinutes(1)));
        Assert.Equal(job.Next.Value.AddMinutes(30), jobs.Find(job.Id)!.Next!.Value, TimeSpan.FromSeconds(2));
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }
}
