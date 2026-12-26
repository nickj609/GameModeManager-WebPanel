using System.Net;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace GmmPanel.Tests;

// panel.db that can be read and not written (a full SD card): people still sign in, a command that worked says so, and Site
// settings → Status tells panel admins
[Collection(AloneCollection.Name)]
public sealed class FullDiskTests : IAsyncLifetime
{
    private const string Said = "Can't save, check the disk";
    private readonly PanelApp _app = new();

    public Task InitializeAsync() => _app.InitializeAsync();
    public Task DisposeAsync() => _app.DisposeAsync();

    // Every write refused, as SQLite refuses it when the disk is full
    private static void Fill(PanelDb db, bool full = true) => db.Write((c, t) =>
    {
        var tables = new List<string>();
        using (SqliteCommand names = PanelDb.Command(c, t, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'"))
        using (SqliteDataReader row = names.ExecuteReader())
            while (row.Read())
                tables.Add(row.GetString(0));
        foreach (string table in tables)
            foreach (string change in new[] { "INSERT", "UPDATE", "DELETE" })
                PanelDb.Execute(c, t, full ? $"CREATE TRIGGER full_{table}_{change} BEFORE {change} ON {table} BEGIN SELECT RAISE(ABORT, 'database or disk is full'); END"
                    : $"DROP TRIGGER full_{table}_{change}");
    });

    [Fact]
    public async Task PeopleSignInAndAKickThatWorkedSaysSo()
    {
        await _app.As(PanelApp.Player).ReadAsync("/bell");   // Known to the bell, so a kick is noted for them
        PanelDb db = _app.Get<PanelStore>().Db;
        Assert.DoesNotContain(Said, await _app.As(PanelApp.Owner).ReadAsync("/site"));
        Fill(db);

        foreach (string steamId in new[] { PanelApp.Owner, PanelApp.ModAlpha, PanelApp.Player })
        {
            PanelApp.Person person = await _app.SignInAsync(steamId);
            foreach (string page in new[] { "/", "/profile", "/bell", "/stats", "/u/" + PanelApp.OnAlpha })
                Assert.Equal((page, HttpStatusCode.OK), (page, (await person.GetAsync(page)).StatusCode));
        }
        PanelApp.Person owner = await _app.SignInAsync(PanelApp.Owner);
        foreach (string page in new[] { "/overview", "/audit", "/moderate?server=Alpha" })
            Assert.Equal((page, HttpStatusCode.OK), (page, (await owner.GetAsync(page)).StatusCode));
        Assert.Contains(Said, await owner.ReadAsync("/site"));

        var commands = _app.Get<GmmPanel.Commands.CommandService>();
        CommandResult kicked = await commands.RunAsync(PanelUser.ForTask(PanelApp.Owner, "Owner", _app.Get<PanelStore>()), "Alpha", "moderate",
            new() { ["source"] = "server", ["list"] = "players", ["action"] = "kick", ["steamid"] = PanelApp.Player });
        Assert.True(kicked.Ok, kicked.Message);
        Assert.Contains(_app.Get<Notices>().For(PanelApp.Player), notice => notice.Kind == "kick");

        HttpResponseMessage left = await _app.As(PanelApp.Player).PostAsync("/signin?handler=SignOut");
        Assert.Equal((HttpStatusCode.Found, "/"), (left.StatusCode, left.Headers.Location?.OriginalString));

        Fill(db, full: false);
        await _app.SignInAsync(PanelApp.Owner);
        Assert.DoesNotContain(Said, await owner.ReadAsync("/site"));
    }

    [Fact]
    public void TheLogSaysItOnceAndWhenItsOver()
    {
        string dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = new PanelStore(dir);
        var log = new Lines();
        var audit = new AuditLog(store, log);
        Assert.False(audit.Failing);
        Fill(store.Db);
        for (int i = 0; i < 20; i++)
            audit.Write("Ann (1)", "kick Dave", "Alpha", true, "Done.");
        Assert.True(audit.Failing);
        Assert.Contains("disk is full", Assert.Single(log.Errors));
        Assert.Equal(20, log.Entries);   // Each one is in the server log all the same

        Fill(store.Db, full: false);
        audit.Write("Ann (1)", "kick Eve", "Alpha", true, "Done.");
        Assert.False(audit.Failing);
        Assert.Equal("kick Eve", Assert.Single(audit.Latest(10)).What);
        TestFolder.Delete(dir);
    }

    private sealed class Lines : ILogger<AuditLog>
    {
        public List<string> Errors { get; } = new();
        public int Entries { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            string line = formatter(state, exception);
            if (logLevel == LogLevel.Error)
                Errors.Add(line);
            else if (line.StartsWith("Audit: ", StringComparison.Ordinal))
                Entries++;
        }
    }
}
