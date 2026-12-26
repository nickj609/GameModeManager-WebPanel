using System.Diagnostics;
using GmmPanel.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// A panel started on a panel.json it can't read: it says which line and stops. It never opens as a new panel, with the setup
// page for everyone and old records cleaned up by the standard limits
public sealed class PanelStartTests : IDisposable
{
    private const string Good = """
        {
          "admins": [{ "steamId": "76561197960265728", "name": "Owner" }],
          "servers": [{ "name": "Surf" }],
          "retention": { "chatDays": 0 }
        }
        """;
    private static readonly string Broken = Good.Replace("\"Surf\" }],", "\"Surf\" }],,");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public PanelStartTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TestFolder.Delete(_dir);

    private string PanelJson => Path.Combine(_dir, "panel.json");

    // The first to ask may swallow the error (the time zone does): the next still gets it, not empty settings
    [Fact]
    public void ABrokenFileIsNeverReadAsEmpty()
    {
        File.WriteAllText(PanelJson, Broken);
        var time = new FakeTime();
        var store = new PanelStore(_dir, time);
        for (int i = 0; i < 4; i++)
        {
            Assert.Contains("Line 3:", Assert.Throws<InvalidDataException>(() => store.Current).Message);
            time.Advance(TimeSpan.FromSeconds(i));
        }
        Assert.Throws<InvalidDataException>(() => store.Change(data => data.MenuName = "Community"));
        Assert.Equal(Broken, File.ReadAllText(PanelJson));
        Assert.Contains("Line 3:", store.CantStart(TimeSpan.Zero));

        File.WriteAllText(PanelJson, Good);
        Assert.Null(store.CantStart(TimeSpan.Zero));
        Assert.Equal("Owner", Assert.Single(store.Current.Admins).Name);
    }

    [Fact]
    public async Task AFileInUseIsWaitedFor()
    {
        File.WriteAllText(PanelJson, Good);
        var store = new PanelStore(_dir);
        var other = new FileStream(PanelJson, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        string? problem = store.CantStart(TimeSpan.FromMilliseconds(300));
        Assert.Contains("panel.json can't be read", problem);
        Assert.ThrowsAny<IOException>(() => store.Current);

        Task letGo = Task.Delay(500).ContinueWith(_ => other.Dispose());
        Assert.Null(store.CantStart(TimeSpan.FromSeconds(30)));
        Assert.Equal("Owner", Assert.Single(store.Current.Admins).Name);
        await letGo;
    }

    [Fact]
    public void ANewPanelStarts()
    {
        var store = new PanelStore(_dir);
        Assert.Null(store.CantStart(TimeSpan.Zero));
        Assert.Empty(store.Current.Admins);

        // Docker makes a folder in place of a mounted file that isn't there
        Directory.CreateDirectory(PanelJson);
        Assert.Contains("isn't a file", new PanelStore(_dir).CantStart(TimeSpan.Zero));
    }

    // The panel itself, as its own process: the exit code Docker and systemd start it again for, and the reason in the
    // console and the log file
    [Fact]
    public async Task ThePanelStopsAndSaysWhichLine()
    {
        File.WriteAllText(PanelJson, Broken);
        var (code, output) = await RunAsync();
        Assert.Equal(1, code);
        Assert.Contains("The panel can't start", output);
        Assert.Contains("Line 3:", output);
        Assert.DoesNotContain("setup code", output);
        Assert.Contains("Line 3:", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(_dir, "logs")))));
        Assert.Equal(Broken, File.ReadAllText(PanelJson));

        // The commands say the same, and change nothing
        (code, output) = await RunAsync("admin", "add", "76561197960265729", "admin");
        Assert.Equal(1, code);
        Assert.Contains("Line 3:", output);
        Assert.Equal(Broken, File.ReadAllText(PanelJson));
    }

    private async Task<(int Code, string Output)> RunAsync(params string[] args)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        foreach (string arg in args.Prepend(typeof(PanelStore).Assembly.Location))
            info.ArgumentList.Add(arg);
        info.Environment["Panel__DataDirectory"] = _dir;
        info.Environment["Urls"] = "http://127.0.0.1:0";
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        using Process process = Process.Start(info)!;
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(), errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token);
            return (process.ExitCode, await output + await errors);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }

    // A null in a list or among named values goes, rather than failing on every page. Not in the admins or servers: a list of
    // nothing would open the setup wizard
    [Fact]
    public void ANullInAListIsLeftOut()
    {
        File.WriteAllText(PanelJson, """
            {"admins": [], "servers": [{"name": "Surf", "tags": [null, "Ranked"]}], "links": [null, {"label": "Discord"}], "menuLinks": [null],
             "pages": {"stats": null}, "permissions": {"rotation": null}}
            """);
        PanelData read = new PanelStore(_dir).Current;
        Assert.Equal("Ranked", Assert.Single(Assert.Single(read.Servers).Tags));
        Assert.Equal("Discord", Assert.Single(read.Links).Label);
        Assert.Empty(read.MenuLinks);
        Assert.Empty(read.Pages);
        Assert.Empty(read.Permissions);

        File.WriteAllText(PanelJson, "{\n  \"servers\": [],\n  \"admins\": [null]\n}");
        Assert.Contains("Line 3: \"admins\" has a null in it", new PanelStore(_dir).CantStart(TimeSpan.Zero));
        File.WriteAllText(PanelJson, "{\n  \"site\": {\n    \"radius\": null\n  }\n}");
        Assert.Contains("Line 3:", new PanelStore(_dir).CantStart(TimeSpan.Zero));
    }

    // -1 is a natural guess for "for ever"; it deleted every player. Days further back than a date can go stopped the panel
    [Fact]
    public void DaysTypedByHandAreKeptWithinReason()
    {
        File.WriteAllText(PanelJson, """{"retention": {"playerDays": -1, "chatDays": 5000000, "logDays": 45}}""");
        Retention keep = new PanelStore(_dir).Current.Retention;
        Assert.Equal((0, 45), (keep.PlayerDays, keep.LogDays));
        Assert.True(DateTimeOffset.UtcNow.AddDays(-keep.ChatDays).Year > 1);
        Assert.Equal(365, keep.AuditDays);
    }
}
