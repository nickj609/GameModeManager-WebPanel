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
        return new Notices(store, new PublicData(registry), new Tickets(store, NullLogger<Tickets>.Instance), new Vips(registry, store), new Ranks(registry, store),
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
        Assert.True(File.Exists(Path.Combine(_dir, PanelDb.ImportedFolder, "notices.json")));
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
        notices.Add(A, "ticket", "Staff replied to your report.", "", "/profile#tickets");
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

    // A backup from before panel.db, restored: its notices.json replaces what's there
    [Fact]
    public void AnOldFileRestoredReplacesTheNotices()
    {
        OldFile();
        Start().Add(B, "kick", "You were kicked from {0}.", "Production", "/profile");
        OldFile();

        Notices notices = Start();
        Assert.Empty(notices.For(B));
        Assert.Equal(2, notices.For(A).Count);
        Assert.True(File.Exists(Path.Combine(_dir, PanelDb.ImportedFolder, "notices-2.json")));
    }
}
