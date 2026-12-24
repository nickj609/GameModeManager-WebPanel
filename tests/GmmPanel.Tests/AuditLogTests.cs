using System.Text.Json;
using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The audit log in panel.db: audit.jsonl imported once, entries kept over a restart, the audit page's search and pages, and
// the retention's clean-up
public sealed class AuditLogTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public AuditLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TestFolder.Delete(_dir);

    private AuditLog Start() => new(new PanelStore(_dir), NullLogger<AuditLog>.Instance);

    // audit.jsonl as the panel wrote it: one entry a line, oldest first
    private void OldFile(params AuditEntry[] entries) =>
        File.WriteAllLines(Path.Combine(_dir, "audit.jsonl"), entries.Select(e => JsonSerializer.Serialize(e, Json)));

    private static AuditEntry Entry(int daysAgo, string who, string what, string? server = null, bool ok = true, string detail = "") =>
        new(DateTimeOffset.UtcNow.AddDays(-daysAgo), who, what, server, ok, detail);

    [Fact]
    public void ImportsTheOldFileOnceAndKeepsIt()
    {
        string old = Path.Combine(_dir, "audit.jsonl");
        File.WriteAllText(old, string.Join("\n",
            JsonSerializer.Serialize(Entry(3, "Ann (1)", "sign in"), Json),
            "",
            "{ not json",
            JsonSerializer.Serialize(Entry(2, "Bob (2)", "map de_dust2", "Production", false, "offline"), Json),
            JsonSerializer.Serialize(Entry(1, "Ann (1)", "permissions"), Json)) + "\n");

        List<AuditEntry> imported = Start().Since(DateTimeOffset.MinValue);

        // A line that doesn't read is skipped, the rest in order, as they were
        Assert.Equal(new[] { "sign in", "map de_dust2", "permissions" }, imported.Select(e => e.What));
        AuditEntry bob = imported[1];
        Assert.Equal(("Bob (2)", "Production", false, "offline"), (bob.Who, bob.Server, bob.Ok, bob.Detail));
        Assert.Null(imported[0].Server);
        Assert.False(File.Exists(old));

        // A restart reads the same back, and doesn't import again
        Assert.Equal(imported, Start().Since(DateTimeOffset.MinValue));
    }

    [Fact]
    public void EntriesStayOverARestart()
    {
        AuditLog audit = Start();
        audit.Write("Ann (1)", "sign in", null, true, "");
        audit.Write("Ann (1)", "map de_dust2", "Production", false, "line\nbreak");

        List<AuditEntry> latest = Start().Latest(10);

        Assert.Equal(new[] { "map de_dust2", "sign in" }, latest.Select(e => e.What));
        Assert.Equal("line\nbreak", latest[0].Detail);
        Assert.Equal("Production", latest[0].Server);
        Assert.True(DateTimeOffset.UtcNow - latest[0].At < TimeSpan.FromMinutes(1));
        Assert.Single(Start().Latest(1));
    }

    // Written in the same millisecond, entries still read in the order they were written
    [Fact]
    public void KeepsTheOrderWithinAMillisecond()
    {
        AuditLog audit = Start();
        for (int i = 0; i < 20; i++)
            audit.Write("Ann (1)", $"task {i} pause", null, true, "");

        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"task {i} pause"), audit.Since(DateTimeOffset.MinValue).Select(e => e.What));
        Assert.Equal(Enumerable.Range(0, 20).Reverse().Select(i => $"task {i} pause"), audit.Find(new AuditSearch(DateTimeOffset.MinValue), newestFirst: true).Select(e => e.What));
    }

    [Fact]
    public void SearchesAsThePageDid()
    {
        OldFile(
            Entry(40, "Ann (1)", "sign in"),
            Entry(5, "Bob (2)", "map de_dust2", "Production", false, "Server offline"),
            Entry(4, "Ann (1)", "permissions", null, true, "z flag"),
            Entry(3, "Çelik (3)", "kick Dave", "deathmatch-2"),
            Entry(2, "Bob (2)", "map de_inferno", "PRODUCTION"),
            Entry(1, "Ann (1)", "retention"));
        AuditLog audit = Start();
        DateTimeOffset week = DateTimeOffset.UtcNow.AddDays(-7);
        List<string> Whats(AuditSearch search) => audit.Find(search).Select(e => e.What).ToList();

        // How far back
        Assert.Equal(6, audit.Count(new AuditSearch(DateTimeOffset.MinValue)));
        Assert.Equal(5, audit.Count(new AuditSearch(week)));
        // The text: in who, what or detail, any case; any language's letters; and the action as the page words it
        Assert.Equal(new[] { "map de_dust2", "map de_inferno" }, Whats(new AuditSearch(week, "BOB")));
        Assert.Equal(new[] { "kick Dave" }, Whats(new AuditSearch(week, "çELIK")));
        Assert.Equal(new[] { "map de_dust2" }, Whats(new AuditSearch(week, " offline ")));
        Assert.Equal(new[] { "permissions", "retention" }, Whats(new AuditSearch(week, "updated")));
        // A server, any case; and the result
        Assert.Equal(new[] { "map de_dust2", "map de_inferno" }, Whats(new AuditSearch(week, Server: "production")));
        Assert.Equal(new[] { "map de_dust2" }, Whats(new AuditSearch(week, Ok: false)));
        Assert.Equal(new[] { "map de_inferno" }, Whats(new AuditSearch(week, "map", "Production", true)));
        Assert.Equal(1, audit.Count(new AuditSearch(week, "map", "Production", true)));
        Assert.Empty(Whats(new AuditSearch(week, "nobody")));
    }

    [Fact]
    public void PagesNewestFirst()
    {
        OldFile(Enumerable.Range(0, 7).Select(i => Entry(10 - i, "Ann (1)", $"page p{i}")).ToArray());
        AuditLog audit = Start();
        var all = new AuditSearch(DateTimeOffset.MinValue);

        Assert.Equal(new[] { "page p6", "page p5", "page p4" }, audit.Find(all, newestFirst: true, 0, 3).Select(e => e.What));
        Assert.Equal(new[] { "page p3", "page p2", "page p1" }, audit.Find(all, newestFirst: true, 3, 3).Select(e => e.What));
        Assert.Equal(new[] { "page p0" }, audit.Find(all, newestFirst: true, 6, 3).Select(e => e.What));
        // Oldest first (the When header's other order)
        Assert.Equal(new[] { "page p0", "page p1" }, audit.Find(all, newestFirst: false, 0, 2).Select(e => e.What));
        // Filtered, then paged
        Assert.Equal(new[] { "page p5" }, audit.Find(new AuditSearch(DateTimeOffset.MinValue, "p5"), newestFirst: true, 0, 3).Select(e => e.What));
    }

    [Fact]
    public void PruneDropsWhatsOlderThanTheCut()
    {
        OldFile(Entry(400, "Ann (1)", "sign in"), Entry(366, "Ann (1)", "permissions"), Entry(10, "Ann (1)", "retention"));
        AuditLog audit = Start();
        audit.Write("Ann (1)", "site look", null, true, "");

        Assert.Equal(2, audit.Prune(DateTimeOffset.UtcNow.AddDays(-365)));
        Assert.Equal(0, audit.Prune(DateTimeOffset.UtcNow.AddDays(-365)));
        Assert.Equal(new[] { "retention", "site look" }, Start().Since(DateTimeOffset.MinValue).Select(e => e.What));
    }

    // A search through a big log counts up to the cap and pages within it; a plain count stays exact
    [Fact]
    public void ASearchCountsUpToTheCapAndPages()
    {
        int many = PanelDb.CountCap + 50;
        OldFile(Enumerable.Range(0, many).Select(i => Entry(1, "Ann (1)", $"kick P{i}")).Append(Entry(1, "Bob (2)", "sign in")).ToArray());
        AuditLog audit = Start();
        var kicks = new AuditSearch(DateTimeOffset.MinValue, "KICK");

        Assert.Equal(PanelDb.CountCap + 1, audit.Count(kicks));
        Assert.Equal(many + 1, audit.Count(new AuditSearch(DateTimeOffset.MinValue)));
        Assert.Equal($"kick P{many - 26}", audit.Find(kicks, newestFirst: true, 25, 25)[0].What);
        Assert.Equal("Over 10,000", GmmPanel.Pages.Format.Total(audit.Count(kicks)));
        Assert.Equal("1 in all", GmmPanel.Pages.Format.Total(audit.Count(new AuditSearch(DateTimeOffset.MinValue, "signed"))));
    }

    // An audit table from before the folded copy: upgraded in place, found by LIKE at once, then the new way once folded
    [Fact]
    public void AnOlderAuditTableIsUpgradedAndFolded()
    {
        var db = new PanelStore(_dir).Db;
        db.Ensure("audit", """
            CREATE TABLE audit (id INTEGER PRIMARY KEY, at INTEGER NOT NULL, who TEXT NOT NULL, what TEXT NOT NULL, server TEXT, ok INTEGER NOT NULL, detail TEXT NOT NULL);
            CREATE INDEX audit_at ON audit (at);
            CREATE INDEX audit_server ON audit (server COLLATE NOCASE, at);
            """);
        db.Write((c, t) => PanelDb.Execute(c, t, "INSERT INTO audit (at, who, what, server, ok, detail) VALUES (@at, 'Ирина (1)', 'sign in', NULL, 1, '')",
            ("@at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));

        AuditLog audit = Start();
        Assert.Single(audit.Find(new AuditSearch(DateTimeOffset.MinValue, "SIGN")));   // Not folded yet: LIKE
        audit.Refold();
        Assert.Single(audit.Find(new AuditSearch(DateTimeOffset.MinValue, "ИРИНА")));   // Any case, any alphabet
        Assert.Single(audit.Find(new AuditSearch(DateTimeOffset.MinValue, "signed in")));   // As the page words it
        Assert.Equal(0L, db.Read(c => PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM audit WHERE find = ''")));
    }

    // More than one chunk: all of it goes, and nothing newer
    [Fact]
    public void PruneTakesABigBacklogInChunks()
    {
        int old = PanelDb.Chunk * 2 + 7;
        OldFile(Enumerable.Range(0, old).Select(i => Entry(400, "Ann (1)", $"old {i}")).Append(Entry(1, "Ann (1)", "new")).ToArray());
        AuditLog audit = Start();

        Assert.Equal(old, audit.Prune(DateTimeOffset.UtcNow.AddDays(-365)));
        Assert.Equal("new", Assert.Single(Start().Since(DateTimeOffset.MinValue)).What);
    }

    // A backup from before panel.db, restored: its audit.jsonl replaces the entries there
    [Fact]
    public void AnOldFileRestoredReplacesTheEntries()
    {
        Start().Write("Ann (1)", "sign in", null, true, "");
        OldFile(Entry(1, "Bob (2)", "permissions"));

        Assert.Equal(new[] { "permissions" }, Start().Since(DateTimeOffset.MinValue).Select(e => e.What));
        Assert.False(File.Exists(Path.Combine(_dir, "audit.jsonl")));
    }
}
