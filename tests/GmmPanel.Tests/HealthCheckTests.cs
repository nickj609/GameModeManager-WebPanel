using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GmmPanel.Tests;

// gmmpanel health: Docker's health check (Cli.cs)
public class HealthCheckTests
{
    private static IConfiguration Settings(string? urls, string? allowedHosts) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Urls"] = urls, ["AllowedHosts"] = allowedHosts }).Build();

    // Where the panel listens, as this machine reaches it
    [Theory]
    [InlineData("http://0.0.0.0:8080", "http://127.0.0.1:8080/healthz")]     // The Docker image
    [InlineData("http://127.0.0.1:5080", "http://127.0.0.1:5080/healthz")]   // appsettings.json
    [InlineData("http://localhost:5085", "http://localhost:5085/healthz")]
    [InlineData("http://*:5000", "http://127.0.0.1:5000/healthz")]
    [InlineData("http://+:5000", "http://127.0.0.1:5000/healthz")]
    [InlineData("http://[::]:8080", "http://[::1]:8080/healthz")]
    [InlineData("https://localhost:7135;http://localhost:5085", "http://localhost:5085/healthz")]   // The http one
    [InlineData(null, "http://127.0.0.1:5080/healthz")]
    public void AsksWhereThePanelListens(string? urls, string expected) =>
        Assert.Equal(expected, Cli.HealthAddress(Settings(urls, null)).Address.ToString());

    // AllowedHosts turns away any other host name, so the check sends the panel's own
    [Theory]
    [InlineData(null, null)]
    [InlineData("*", null)]
    [InlineData(";", null)]   // docker-compose.yml without the host names in .env: any host is allowed
    [InlineData("panel.example.com;agent.example.com", "panel.example.com")]
    [InlineData(" panel.example.com ; agent.example.com", "panel.example.com")]
    [InlineData("*.example.com", "health.example.com")]
    public void SendsAnAllowedHostName(string? allowedHosts, string? expected) =>
        Assert.Equal(expected, Cli.HealthAddress(Settings("http://0.0.0.0:8080", allowedHosts)).Host);

    // A real server with AllowedHosts set, as in Docker: answers with the panel's name, turns the check away without it,
    // and once it's stopped the check fails
    [Fact]
    public async Task ChecksARunningServer()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["AllowedHosts"] = "panel.example.com;agent.example.com";
        builder.Logging.ClearProviders();
        await using WebApplication app = builder.Build();
        app.MapGet("/healthz", () => "ok");
        await app.StartAsync();
        string url = app.Urls.Single();

        Assert.Equal(0, Cli.Health(Settings(url, "panel.example.com;agent.example.com")));
        Assert.Equal(1, Cli.Health(Settings(url, null)));
        await app.StopAsync();
        Assert.Equal(1, Cli.Health(Settings(url, "panel.example.com;agent.example.com")));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Most of panel.db damaged: "SELECT 1" still answers then, reading the tables doesn't
    [Fact]
    public void UnhealthyWhenTheDatabaseIsDamaged()
    {
        string folder = Path.Combine(Path.GetTempPath(), "gmmpanel-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var clock = new Clock();
            var store = new Data.PanelStore(folder);
            store.Db.Ensure("things", "CREATE TABLE things (id TEXT PRIMARY KEY)");
            store.Db.Write((c, t) => Data.PanelDb.Execute(c, t, "INSERT INTO things (id) VALUES ('kept')"));
            var health = new Health(store, Microsoft.Extensions.Logging.Abstractions.NullLogger<Health>.Instance, clock);
            Assert.Null(health.Problem());
            Assert.Equal(1L, store.Db.Read(c => Data.PanelDb.Scalar<long>(c, null, "SELECT COUNT(*) FROM things")));   // Its write is undone

            store.Db.Read(c => Data.PanelDb.Execute(c, null, "PRAGMA wal_checkpoint(TRUNCATE)"));
            Data.PanelDb.Release(folder);
            using (var file = new FileStream(Path.Combine(folder, Data.PanelDb.FileName), FileMode.Open, FileAccess.Write))
            {
                file.Position = 4096;
                file.Write(Enumerable.Repeat((byte)0xFF, (int)file.Length - 4096).ToArray());
            }
            clock.Now += Health.Kept;
            Assert.StartsWith("the database", health.Problem());
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }

    // Another writer (a big cleanup) is no fault, and isn't waited for longer than a second or so: Docker gives the check 5
    [Fact]
    public void ItDoesntWaitForAnotherWriter()
    {
        string folder = Path.Combine(Path.GetTempPath(), "gmmpanel-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new Data.PanelStore(folder);
            var health = new Health(store, Microsoft.Extensions.Logging.Abstractions.NullLogger<Health>.Instance);
            var clock = new System.Diagnostics.Stopwatch();
            store.Db.Write((c, t) =>
            {
                Data.PanelDb.Execute(c, t, "UPDATE schema SET store = store");
                clock.Start();
                Assert.Null(health.Problem());
                clock.Stop();
            });
            Assert.InRange(clock.ElapsedMilliseconds, 0, 4000);
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }

    // /healthz itself: the database answers and the data folder takes a write, asked at most once a minute
    [Fact]
    public void HealthyWhenTheDatabaseAndFolderWork()
    {
        string folder = Path.Combine(Path.GetTempPath(), "gmmpanel-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var clock = new Clock();
            var health = new Health(new Data.PanelStore(folder), Microsoft.Extensions.Logging.Abstractions.NullLogger<Health>.Instance, clock);
            Assert.Null(health.Problem());
            Assert.Empty(Directory.GetFiles(folder, ".healthz-*"));

            // The folder gone (a lost volume): kept "ok" for the rest of the minute, then unhealthy
            TestFolder.Delete(folder);
            Assert.Null(health.Problem());
            clock.Now += Health.Kept;
            Assert.NotNull(health.Problem());
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }
}
