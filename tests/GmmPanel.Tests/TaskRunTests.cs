using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// Tasks: what someone is offered, how many of their commands one uses, and what a run becomes after the panel was off
public sealed class TaskRunTests : IDisposable
{
    private const string Owner = "76561198000000000";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTime _time = new();
    private readonly AgentRegistry _registry = new();
    private readonly List<IDisposable> _opened = new();
    private PanelStore _store = null!;
    private Jobs _jobs = null!;

    public void Dispose()
    {
        _opened.ForEach(o => o.Dispose());
        TestFolder.Delete(_dir);
    }

    private TaskRunner Panel(string[] servers, params Jobs.Job[] jobs)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), JsonSerializer.Serialize(new { admins = new[] { new { steamId = Owner } }, servers = servers.Select(name => new { name }) }));
        File.WriteAllText(Path.Combine(_dir, "jobs.json"), JsonSerializer.Serialize(jobs, JsonSerializerOptions.Web));
        _store = new PanelStore(_dir);
        _jobs = new Jobs(_store, NullLogger<Jobs>.Instance);
        var vips = new Vips(_registry, _store);
        var history = new History(_store, NullLogger<History>.Instance);
        var http = new HttpClient();
        _opened.AddRange(new IDisposable[] { history, http });
        var notices = new Notices(_store, new PublicData(_registry), new Tickets(_store, NullLogger<Tickets>.Instance), vips, new Ranks(_registry, _store, new UserPrefs(_store, NullLogger<UserPrefs>.Instance)), new Stores(_registry, history), NullLogger<Notices>.Instance);
        var commands = new CommandService(_registry, new AuditLog(_store, NullLogger<AuditLog>.Instance), new AccessService(_registry, new MemoryCache(new MemoryCacheOptions()), vips),
            new Discord(_store, http, NullLogger<Discord>.Instance, new ServiceCollection().BuildServiceProvider()), notices, vips);
        return new TaskRunner(commands, _registry, _store);
    }

    private Jobs.Job Restart(string id, DateTimeOffset next, params string[] servers) => new()
    {
        Id = id, Kind = "restart", Servers = servers.ToList(), When = "once", At = next, Next = next, BySteamId = Owner, Created = next.AddDays(-20)
    };

    private JobClock Clock(TaskRunner runner) => new(_jobs, runner, _store, NullLogger<JobClock>.Instance, time: _time);

    private static Access Staff(params string[] flags) => new(true, false, flags.ToHashSet(StringComparer.OrdinalIgnoreCase), new());

    private static string Offered(Access access, StatusSnapshot? status) => string.Join(' ', TaskKinds.Menu.Where(k => TaskKinds.Allowed(k.Id, access, status)).Select(k => k.Id));

    // A moderator was offered every kind, and each server refused all but one
    [Fact]
    public void OnlyWhatTheirFlagsAllowIsOffered()
    {
        Assert.Equal("restart", Offered(Staff("@css/generic", "@css/kick", "@css/chat"), null));
        Assert.Equal("mode nextmode map restart", Offered(Staff("@css/generic", "@css/changemap"), null));
        Assert.Equal("setting action rotation", Offered(Staff("@css/cvar"), null));
        Assert.Equal("say sayall console", Offered(Staff("@css/rcon"), null));
        Assert.Equal(string.Join(' ', TaskKinds.Menu.Select(k => k.Id)), Offered(Staff("@css/root"), null));

        // By the server's own flags where it has them
        var status = new StatusSnapshot { Rounds = new() { Flag = "@css/ban" }, Actions = { new() { Name = "bots", Flag = "@css/generic" } }, Settings = { new() { Name = "bhop", Flag = "@css/cheats" } } };
        Assert.Equal("action", Offered(Staff("@css/generic"), status));
        Assert.Equal("rotation", Offered(Staff("@css/cvar"), status));
        Assert.True(TaskKinds.AnyAllowed(Staff("@css/generic"), status));
        Assert.False(TaskKinds.AnyAllowed(Staff("@css/kick"), status));
    }

    // One task is one command, however many servers it's for; past the 30 none of its servers get it
    [Fact]
    public async Task ATaskOnManyServersCountsOnce()
    {
        string[] names = Enumerable.Range(1, 40).Select(i => $"S{i}").ToArray();
        TaskRunner runner = Panel(names);
        var servers = names.Select(name => new FakeServer(_registry, name)).ToList();
        PanelUser owner = PanelUser.ForTask(Owner, "Owner", _store);
        async Task<int> RunAsync() => (await runner.RunAsync(owner, TaskKinds.Find("restart")!, new(), names, false, null)).Count(r => r.Ok);
        for (int run = 1; run <= 30; run++)
            Assert.Equal(40, await RunAsync());
        Assert.Equal(0, await RunAsync());
        Assert.All(servers, s => Assert.Equal(30, s.Asked("restart_match")));
    }

    // The panel is back before its servers are: a task due meanwhile waits for them, so it doesn't fail or get lost
    [Fact]
    public async Task ATaskDueAsThePanelStartsWaitsForItsServers()
    {
        DateTimeOffset now = _time.GetUtcNow();
        TaskRunner runner = Panel(new[] { "Surf", "Away" }, Restart("back", now.AddMinutes(-9.5), "Surf", "NoLongerHere"), Restart("away", now.AddMinutes(-3), "Away"), Restart("late", now.AddMinutes(-11), "Away"));
        JobClock clock = Clock(runner);
        await clock.StartAsync(CancellationToken.None);
        await UntilAsync(() => _time.Waiting == 1);
        async Task PassAsync(int seconds)
        {
            for (int i = 0; i < seconds; i += 15)
            {
                _time.Advance(TimeSpan.FromSeconds(15));
                await Task.Delay(20);
            }
        }

        await PassAsync(60);
        await UntilAsync(() => _jobs.Find("late")!.Next == null);
        Assert.Equal(TaskResult.Missed, Last("late").Key);
        Assert.NotNull(_jobs.Find("back")!.Next);

        var surf = new FakeServer(_registry, "Surf");
        await PassAsync(15);
        await UntilAsync(() => _jobs.Find("back")!.Next == null);
        Assert.Equal(1, surf.Asked("restart_match"));
        Assert.NotNull(_jobs.Find("away")!.Next);

        // One that stays away isn't waited for longer than a server takes to come back
        await PassAsync(60);
        await UntilAsync(() => _jobs.Find("away")!.Next == null);
        Assert.Equal((TaskResult.Ran, 0, 1), (Last("away").Key, Last("away").Ok, Last("away").All));
        await clock.StopAsync(CancellationToken.None);
    }

    // Missed by more than a week (the panel was off that long): it says so for a week from when the panel was back
    [Fact]
    public async Task ATaskMissedLongAgoIsStillListed()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        JobClock clock = Clock(Panel(new[] { "Surf" }, Restart("old", now.AddDays(-12), "Surf")));
        await clock.TickAsync(now, CancellationToken.None);
        Assert.Equal(TaskResult.Missed, Last("old").Key);

        _jobs.Add(new Jobs.Job { Kind = "restart", When = "every", Every = 30 });
        string other = _jobs.List().Single(j => j.When == "every").Id;
        _jobs.Ran(other, now.AddDays(6), "{}", missed: false);
        Assert.NotNull(_jobs.Find("old"));
        _jobs.Ran(other, now.AddDays(8), "{}", missed: false);
        Assert.Null(_jobs.Find("old"));
    }

    // "Only with players" at night: nothing failed
    [Fact]
    public void ASkippedRunIsntAFailure()
    {
        static TaskResult Of(params (bool Ok, bool Skipped)[] runs) => TaskResult.Read(TaskResult.From(runs.Select(r => new TaskRunner.ServerResult("Surf", r.Ok, r.Skipped, "")).ToList()).ToStored());
        Assert.Equal(("off", "Nobody on"), Of((true, true), (true, true)).Status());
        Assert.Equal("bad", Of((true, true), (false, false)).Status().Css);
        Assert.Equal("warn", Of((true, true), (true, false)).Status().Css);
        Assert.Equal("ok", Of((true, false)).Status().Css);
    }

    private TaskResult Last(string id) => TaskResult.Read(_jobs.Find(id)!.LastResult);

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }
}

// The page itself, for those same people
[Collection(AloneCollection.Name)]
public sealed class TaskPageTests(PanelApp app) : IClassFixture<PanelApp>
{
    [Fact]
    public async Task ThePageOffersEachPersonTheirOwn()
    {
        string moderator = await app.As(PanelApp.ModAlpha).ReadAsync("/tasks"), owner = await app.As(PanelApp.Owner).ReadAsync("/tasks");
        Assert.Contains("<option value=\"restart\">", moderator);
        foreach (string kind in new[] { "mode", "nextmode", "map", "setting", "rotation", "say", "console" })
        {
            Assert.DoesNotContain($"<option value=\"{kind}\">", moderator);
            Assert.Contains($"<option value=\"{kind}\">", owner);
        }
        Assert.DoesNotContain("name=\"mode\"", moderator);   // Nor the first one's fields
        Assert.Contains("name=\"mode\"", owner);
        Assert.DoesNotContain("name=\"mode\"", await app.As(PanelApp.ModAlpha).ReadAsync("/tasks?handler=Fields&kind=mode"));
    }
}
