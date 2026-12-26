using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The bell's notices in panel.db: notices.json imported once, and what's added, read and cleared kept over a restart, in the
// same order, the newest 30 each
public sealed class NoticesTests : IDisposable
{
    private const string A = "76561197960265728", B = "76561197960265729", Stranger = "76561197960265730";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly List<History> _histories = new();

    public NoticesTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), "{}");
    }

    public void Dispose()
    {
        foreach (History history in _histories)
            history.Dispose();
        TestFolder.Delete(_dir);
    }

    // A panel starting: a new instance on the same folder
    private Notices Start()
    {
        var store = new PanelStore(_dir);
        var registry = new AgentRegistry();
        var history = new History(store, NullLogger<History>.Instance);
        _histories.Add(history);
        return new Notices(store, new PublicData(registry), new Tickets(store, NullLogger<Tickets>.Instance), new Vips(registry, store), new Ranks(registry, store, new UserPrefs(store, NullLogger<UserPrefs>.Instance)),
            new Stores(registry, history), NullLogger<Notices>.Instance);
    }

    // notices.json as the panel wrote it: A with two notices (one read) and where things stood, B with none
    private void OldFile()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var people = new Dictionary<string, Notices.Person>
        {
            [A] = new()
            {
                Checked = now.AddMinutes(-5), Role = "Moderator", Records = new() { ["bans|BAN|2026-01-01|cheating"] = "EXPIRED" },
                Missions = new() { "easy|5|10|kills|" }, Expiring = new() { "7|1767225600" },
                Items = new()
                {
                    new Notices.Notice("aaaa", now.AddHours(-2), "ban", "You were banned ({0}).", "1d: cheating", "/profile", true),
                    new Notices.Notice("bbbb", now.AddHours(-1), "ended", "Your ban is over.", "", "/profile", false)
                }
            },
            [B] = new() { Checked = now.AddMinutes(-5), Role = "Player" }
        };
        File.WriteAllText(Path.Combine(_dir, "notices.json"), JsonSerializer.Serialize(people, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    }

    private string State(string steamId) =>
        new PanelStore(_dir).Db.Read(c => PanelDb.Scalar<string>(c, null, "SELECT state FROM notices WHERE steam_id = @id", ("@id", steamId))) ?? "";

    [Fact]
    public void ImportsTheOldFileOnceAndKeepsIt()
    {
        OldFile();
        Notices notices = Start();

        Assert.Equal(new[] { "bbbb", "aaaa" }, notices.For(A).Select(n => n.Id));   // Newest first
        Assert.Equal(1, notices.Unread(A));
        Assert.Empty(notices.For(B));
        Assert.Equal("1d: cheating", notices.For(A)[1].Value);
        Assert.False(File.Exists(Path.Combine(_dir, "notices.json")));
        // Where things stood is kept with them, but not their notices twice
        string state = State(A);
        Assert.Contains("Moderator", state);
        Assert.Contains("bans|BAN|2026-01-01|cheating", state);
        Assert.Contains("7|1767225600", state);
        Assert.DoesNotContain("aaaa", state);

        // A restart reads the same back
        Notices again = Start();
        Assert.Equal(notices.For(A), again.For(A));
        Assert.Equal(1, again.Unread(A));
    }

    [Fact]
    public void AddReadAndClearStayOverARestart()
    {
        OldFile();
        Start().Add(A, "kick", "You were kicked from {0}.", "Production", "/profile");

        Notices notices = Start();
        Assert.Equal(new[] { "kick", "ended", "ban" }, notices.For(A).Select(n => n.Kind));
        Assert.Equal("Production", notices.For(A)[0].Value);
        Assert.Equal(2, notices.Unread(A));
        notices.MarkRead(A);

        notices = Start();
        Assert.Equal(0, notices.Unread(A));
        Assert.Equal(3, notices.For(A).Count);
        notices.Clear(A);

        // Cleared, they're still someone who gets notices; where things stood stays
        notices = Start();
        Assert.Empty(notices.For(A));
        Assert.Contains("Moderator", State(A));
        notices.Add(A, "ticket", "Staff replied to your report.", "", "/profile?tab=tickets");
        Assert.Equal(1, Start().Unread(A));
    }

    // Only people who use the panel get notices
    [Fact]
    public void NobodyNewGetsANotice()
    {
        OldFile();
        Notices notices = Start();
        notices.Add(Stranger, "kick", "You were kicked from {0}.", "Production", "/profile");

        Assert.Empty(Start().For(Stranger));
        Assert.Equal("", State(Stranger));
    }

    // The newest 30 each, in the same order after a restart, notices added in the same millisecond too
    [Fact]
    public void KeepsTheNewestThirtyInOrder()
    {
        OldFile();
        Notices notices = Start();
        for (int i = 0; i < 40; i++)
            notices.Add(B, "kick", "You were kicked from {0}.", $"server-{i}", "/profile");
        List<Notices.Notice> before = notices.For(B);

        Assert.Equal(Enumerable.Range(10, 30).Reverse().Select(i => $"server-{i}"), before.Select(n => n.Value));
        Assert.Equal(before.Select(n => n.Id), Start().For(B).Select(n => n.Id));
        Assert.Equal(30L, new PanelStore(_dir).Db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM notices_items WHERE steam_id = @id", ("@id", B))));
        Assert.Equal(2, Start().For(A).Count);   // Someone else's untouched
    }

    // panel.db keeps times to the millisecond: notices from the same one still read newest first, whatever the file's order
    [Fact]
    public void NoticesFromTheSameMillisecondKeepTheirOrder()
    {
        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Notices.Notice Item(string id, int ticks) => new(id, at.AddTicks(ticks), "kick", "You were kicked from {0}.", id, "/profile", false);
        var people = new Dictionary<string, Notices.Person> { [A] = new() { Items = new() { Item("second", 2), Item("third", 4), Item("first", 0) } } };
        File.WriteAllText(Path.Combine(_dir, "notices.json"), JsonSerializer.Serialize(people, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        Assert.Equal(new[] { "third", "second", "first" }, Start().For(A).Select(n => n.Id));
        Assert.Equal(new[] { "third", "second", "first" }, Start().For(A).Select(n => n.Id));
    }

    // A first check only notes where things stand; it's kept, so after a restart they're someone who gets notices
    [Fact]
    public async Task AFirstCheckIsKept()
    {
        Notices notices = Start();
        PanelUser user = PanelUser.ForTask(A, "Ann", new PanelStore(_dir));
        await notices.CheckQuickAsync(user, new Access(true, true, new HashSet<string>(), new List<string>()));

        Assert.Empty(notices.For(A));
        Assert.Contains("Admin", State(A));
        Start().Add(A, "kick", "You were kicked from {0}.", "Production", "/profile");
        Assert.Single(Start().For(A));
    }

    // A notices.json that's waited for (one fixed and put back) replaces what's there
    private void Expect()
    {
        using var connection = new PanelStore(_dir).Db.Open();
        PanelDb.Expect(connection, "notices");
    }

    [Fact]
    public void AnOldFileRestoredReplacesTheNotices()
    {
        OldFile();
        Start().Add(B, "kick", "You were kicked from {0}.", "Production", "/profile");
        OldFile();
        Expect();

        Notices notices = Start();
        Assert.Empty(notices.For(B));
        Assert.Equal(2, notices.For(A).Count);
        Assert.False(File.Exists(Path.Combine(_dir, "notices.json")));
    }

    // ---------- How often the servers are read (the bell's load on them) ----------

    private Notices Start(Tickets tickets)
    {
        var store = new PanelStore(_dir);
        var registry = new AgentRegistry();
        var history = new History(store, NullLogger<History>.Instance);
        _histories.Add(history);
        return new Notices(store, new PublicData(registry), tickets, new Vips(registry, store), new Ranks(registry, store, new UserPrefs(store, NullLogger<UserPrefs>.Instance)), new Stores(registry, history), NullLogger<Notices>.Instance);
    }

    private Tickets NewTickets() => new(new PanelStore(_dir), NullLogger<Tickets>.Instance);

    private static readonly Access Player = new(true, false, new HashSet<string>(), new List<string>());

    private void Stood(Notices.Person person)
    {
        File.WriteAllText(Path.Combine(_dir, "notices.json"), JsonSerializer.Serialize(new Dictionary<string, Notices.Person> { [A] = person }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Expect();
    }

    // 2 minutes after news, then twice as long for each quiet check, up to 10
    [Fact]
    public void QuietChecksWaitLonger()
    {
        Assert.Equal(new[] { 2.0, 4, 8, 10, 10 }, Enumerable.Range(0, 5).Select(q => Notices.Gap(q).TotalMinutes));
    }

    // An answered report is the panel's own news: the bell says it at its next look, even while the servers aren't due to be
    // read again, and only once, after a restart too
    [Fact]
    public async Task AnAnsweredReportIsToldAtTheNextLookOnce()
    {
        Tickets tickets = NewTickets();
        Notices notices = Start(tickets);
        PanelUser user = PanelUser.ForTask(A, "Ann", new PanelStore(_dir));
        Assert.Null(tickets.Add(new Tickets.Ticket { Kind = "report", Server = "Production", SteamId = A, TargetSteamId = B, Text = "Wallhacks all game long." }));
        await notices.CheckQuickAsync(user, Player);   // The first: notes where things stand
        Assert.Empty(notices.For(A));

        await Task.Delay(20);
        string id = tickets.By(A).Single().Id;
        Assert.True(tickets.SetStatus(id, "CLOSED", "Mod", "5", "Ban", 60));
        await Task.Delay(20);
        await notices.CheckQuickAsync(user, Player);   // Within the 2 minutes: the servers aren't read
        Assert.Equal(new[] { "Your report was answered." }, notices.For(A).Select(n => n.Text));

        await notices.CheckQuickAsync(user, Player);
        Assert.Single(notices.For(A));
        Notices again = Start(NewTickets());
        await again.CheckQuickAsync(user, Player);
        Assert.Single(again.For(A));
    }

    // A role is only compared with rights known on every server: not knowing one isn't "You're no longer Moderator"
    [Fact]
    public async Task UnknownRightsChangeNoRole()
    {
        PanelUser user = PanelUser.ForTask(A, "Ann", new PanelStore(_dir));
        Stood(new Notices.Person { Checked = DateTimeOffset.UtcNow.AddMinutes(-5), Role = "Moderator" });
        Notices notices = Start();
        await notices.CheckQuickAsync(user, null);
        Assert.Empty(notices.For(A));
        Assert.Contains("\"role\":\"Moderator\"", State(A));
        Assert.Contains("\"quiet\":1", State(A));   // Nothing new: the next read waits 4 minutes

        Stood(new Notices.Person { Checked = DateTimeOffset.UtcNow.AddMinutes(-5), Role = "Moderator", Quiet = 1 });   // Due: 4 minutes
        notices = Start();
        await notices.CheckQuickAsync(user, Player);
        Assert.Equal("You're no longer {0}.", Assert.Single(notices.For(A)).Text);
        Assert.Contains("\"quiet\":0", State(A));   // News: the next read is in 2 minutes again
    }

    // A quiet person isn't read again until their gap has passed
    [Fact]
    public async Task AQuietPersonIsReadLessOften()
    {
        PanelUser user = PanelUser.ForTask(A, "Ann", new PanelStore(_dir));
        DateTimeOffset checkedAt = DateTimeOffset.UtcNow.AddMinutes(-3);
        Stood(new Notices.Person { Checked = checkedAt, Role = "Moderator", Quiet = 1 });   // Waits 4 minutes
        Notices notices = Start();
        await notices.CheckQuickAsync(user, Player);
        Assert.Empty(notices.For(A));   // Not read: the role isn't compared yet
        Assert.Contains("\"role\":\"Moderator\"", State(A));
        Assert.Contains("\"quiet\":1", State(A));
    }

    // Last read by a clock that was ahead (a Raspberry Pi before it knew the time): they're read again now, not once that hour
    // has come
    [Fact]
    public async Task AClockPutBackDoesntStopTheReads()
    {
        PanelUser user = PanelUser.ForTask(A, "Ann", new PanelStore(_dir));
        Stood(new Notices.Person { Checked = DateTimeOffset.UtcNow.AddDays(20), StoreChecked = DateTimeOffset.UtcNow.AddDays(20), Role = "Moderator" });
        Notices notices = Start();
        await notices.CheckQuickAsync(user, Player);
        Assert.Equal("You're no longer {0}.", Assert.Single(notices.For(A)).Text);
        Assert.True(JsonSerializer.Deserialize<Notices.Person>(State(A), JsonSerializerOptions.Web)!.Checked < DateTimeOffset.UtcNow.AddMinutes(1));
    }

    // Each person's finished check is let go of, so the panel doesn't hold one for everyone who ever came
    [Fact]
    public async Task FinishedChecksAreLetGo()
    {
        Notices notices = Start();
        var store = new PanelStore(_dir);
        await notices.CheckQuickAsync(PanelUser.ForTask(A, "Ann", store), Player);
        await notices.CheckQuickAsync(PanelUser.ForTask(B, "Bob", store), Player);
        Assert.Equal(2, notices.Held);
        notices.LetGoNow();
        Assert.Equal(0, notices.Held);
    }
}
