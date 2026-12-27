using System.Text.Json;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Pages;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// A log a test can read
public sealed class Lines : ILogger
{
    public List<string> All { get; } = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> text) { lock (All) All.Add(text(state, error)); }
}

// panel.json's changes: each reads what's on disk, changes it and saves it before the next reads, so none is lost; a
// change can be refused; a form's stamp tells when someone saved its section since the page opened
public sealed class PanelStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public void Dispose() => TestFolder.Delete(_dir);

    [Fact]
    public async Task ChangesAtOnceAreAllKept()
    {
        var store = new PanelStore(_dir);
        store.Change(data => data.Admins.Add(new AdminEntry { SteamId = "76561197960265728", Name = "Owner" }));
        // Two "admins" saving at once, again and again: one adds links, the other footer text
        var links = Task.Run(() => Parallel.For(0, 40, i => store.Change(data => data.Links.Add(new LinkEntry { Label = $"L{i}", Url = "https://example.gg" }))));
        var menu = Task.Run(() => Parallel.For(0, 40, i => store.Change(data => data.MenuLinks.Add(new MenuLink { Label = $"M{i}", Url = "/rules" }))));
        await Task.WhenAll(links, menu);

        PanelData saved = JsonSerializer.Deserialize<PanelData>(File.ReadAllText(Path.Combine(_dir, "panel.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(40, saved.Links.Count);
        Assert.Equal(40, saved.MenuLinks.Count);
        Assert.Equal("Owner", Assert.Single(saved.Admins).Name);
    }

    [Fact]
    public void ARefusedChangeSavesNothing()
    {
        var store = new PanelStore(_dir);
        store.Change(data => data.MenuName = "Community");
        Assert.Equal("No", store.TryChange(data =>
        {
            data.MenuName = "Changed";
            return "No";
        }));
        Assert.Equal("Community", store.Current.MenuName);

        Assert.NotNull(store.AddServer("Surf", "Surf EU"));
        Assert.Null(store.AddServer("surf", "Another"));   // Taken (any case): its token stays
        ServerEntry surf = Assert.Single(store.Current.Servers);
        Assert.Equal("Surf EU", surf.DisplayName);
    }

    private string PanelJson => Path.Combine(_dir, "panel.json");

    // panel.json broken by an edit while the panel runs: it goes on with what it had, says so once, and reads it again once
    // it's fixed. Nobody is signed out and no server cut off meanwhile
    [Fact]
    public void ABrokenEditKeepsTheSettingsTheyHad()
    {
        var time = new FakeTime();
        var log = new Lines();
        var store = new PanelStore(_dir, time) { Logger = log };
        store.Change(data => data.Admins.Add(new AdminEntry { SteamId = "76561197960265728", Name = "Owner" }));
        string good = File.ReadAllText(PanelJson);

        File.WriteAllText(PanelJson, "{\n  \"admins\": [],\n  \"dim\" 5\n}");
        for (int i = 0; i < 5; i++)
        {
            time.Advance(TimeSpan.FromSeconds(3));
            Assert.Equal("Owner", Assert.Single(store.Current.Admins).Name);
        }
        Assert.Equal((3L, false), (store.FileProblem!.Line, store.FileProblem.Missing));
        Assert.Single(log.All);

        // Gone altogether (an editor that deletes and writes anew): the same
        File.Delete(PanelJson);
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal("Owner", Assert.Single(store.Current.Admins).Name);
        Assert.True(store.FileProblem!.Missing);

        File.WriteAllText(PanelJson, good.Replace("Owner", "Renamed"));
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal("Renamed", Assert.Single(store.Current.Admins).Name);
        Assert.Null(store.FileProblem);
        Assert.Equal(3, log.All.Count);

        // A panel starting on a broken one still refuses to (UnreadablePanelJsonStopsThePanel); an empty one too
        File.WriteAllText(PanelJson, "null");
        Assert.Throws<InvalidDataException>(() => new PanelStore(_dir).Current);
    }

    // A section emptied by hand: the admins or servers aren't taken for none (that would open the setup wizard again), and
    // the rest have their defaults rather than failing on every page that reads them
    [Fact]
    public void ASectionWrittenAsNullHasItsDefault()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PanelJson, """{"admins": null, "servers": []}""");
        Assert.Contains("admins", Assert.Throws<InvalidDataException>(() => new PanelStore(_dir).Current).Message);

        File.WriteAllText(PanelJson, """{"admins": [{"steamId": "76561197960265728", "name": null}], "servers": [], "site": null, "links": null, "rules": null, "stats": null, "retention": {}}""");
        PanelData read = new PanelStore(_dir).Current;
        Assert.Equal((0, "", 100), (read.Links.Count, read.Rules, read.Stats.MinKills));
        Assert.NotNull(read.Site);
        Assert.Equal("", Assert.Single(read.Admins).Name);
    }

    // A setting saved in the panel meanwhile goes in, over the broken file, which is kept beside it
    [Fact]
    public void ASaveOverABrokenEditKeepsWhatWasTyped()
    {
        var store = new PanelStore(_dir, new FakeTime());
        store.Change(data => data.MenuName = "Community");
        File.WriteAllText(PanelJson, "{ \"menuName\": \"Half done\"");
        store.Change(data => data.Rules = "Be nice");

        Assert.Null(store.FileProblem);
        PanelData saved = new PanelStore(_dir).Current;
        Assert.Equal(("Community", "Be nice"), (saved.MenuName, saved.Rules));
        var (file, kept) = Assert.Single(JsonFile.Unreadable(_dir));
        Assert.Equal("panel.json", file);
        Assert.Contains("Half done", File.ReadAllText(Path.Combine(_dir, kept)));
    }

    // The clock put back an hour: a change made outside the panel (the command line, a replaced token) is still seen at once
    [Fact]
    public void AClockPutBackDoesntDelayAChange()
    {
        var time = new FakeTime();
        var store = new PanelStore(_dir, time);
        store.Change(data => data.Servers.Add(new ServerEntry { Name = "Surf" }));
        Assert.Single(store.Current.Servers);
        time.SetClock(time.GetUtcNow().AddHours(-1));
        new PanelStore(_dir).Change(data => data.Servers.Clear());
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Empty(store.Current.Servers);
    }

    // The setup wizard: one first admin however many sign-ins finish at once, and none once another process (the command
    // line) has added one, even while this panel's copy of panel.json is still the one from before
    [Fact]
    public async Task SetupMakesOneFirstAdmin()
    {
        var store = new PanelStore(_dir);
        var setup = new SetupState(store, NullLogger<SetupState>.Instance, new EphemeralDataProtectionProvider());
        HttpContext Proven()
        {
            var proving = new DefaultHttpContext();
            setup.Prove(proving, "Owner");
            var http = new DefaultHttpContext();
            http.Request.Headers.Cookie = proving.Response.Headers.SetCookie.ToString().Split(';')[0];
            return http;
        }

        AdminEntry?[] claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => setup.Claim(Proven(), $"7656119800000001{i}"))));
        Assert.Single(claims, claim => claim != null);
        Assert.Single(store.Current.Admins);
        Assert.Null(setup.Claim(new DefaultHttpContext(), "76561198000000020"));   // No proof of the code

        string other = Path.Combine(_dir, "other");
        var fresh = new PanelStore(other);
        var wizard = new SetupState(fresh, NullLogger<SetupState>.Instance, new EphemeralDataProtectionProvider());
        Assert.True(wizard.Needed);   // Read now, so the next 2 seconds use this copy
        new PanelStore(other).Change(data => data.Admins.Add(new AdminEntry { SteamId = "76561198000000030", Name = "From the CLI" }));
        var http = new DefaultHttpContext();
        var proof = new DefaultHttpContext();
        wizard.Prove(proof, "Late");
        http.Request.Headers.Cookie = proof.Response.Headers.SetCookie.ToString().Split(';')[0];
        Assert.Null(wizard.Claim(http, "76561198000000031"));
        Assert.Equal("From the CLI", Assert.Single(fresh.Current.Admins).Name);
    }

    // A new server and what's saved with it (the wizard's agent address) go in as one change, or not at all
    [Fact]
    public void AServerAndItsAgentAddressAreOneChange()
    {
        var store = new PanelStore(_dir);
        Assert.NotNull(store.AddServer("Surf", "Surf EU", data => data.AgentUrl = "wss://agent.example.gg/agent"));
        Assert.Equal("wss://agent.example.gg/agent", store.Current.AgentUrl);
        Assert.Null(store.AddServer("SURF", "", data => data.AgentUrl = "wss://other.example.gg/agent"));
        Assert.Equal("wss://agent.example.gg/agent", store.Current.AgentUrl);
        Assert.Equal("Surf EU", Assert.Single(store.Current.Servers).DisplayName);
    }

    [Fact]
    public void AStampChangesWithItsSection()
    {
        var look = new SiteLook { Name = "Example.gg" };
        string before = SiteModel.Stamp(look);
        Assert.Equal(before, SiteModel.Stamp(new SiteLook { Name = "Example.gg" }));
        look.Accent = "#3366ff";
        Assert.NotEqual(before, SiteModel.Stamp(look));
        Assert.Equal(16, before.Length);
    }

    // A bar, a line or a ring in the accent (--mark) shows in both themes, however pale or dark the accent is; the default stays
    // the owner's orange
    [Theory]
    [InlineData("#f4d58d")]
    [InlineData("#7a1f1f")]
    [InlineData("#ffffff")]
    [InlineData("#1e3a8a")]
    [InlineData(SiteLook.DefaultAccent)]
    public void AnAccentsMarksShowInBothThemes(string accent)
    {
        Assert.True(SiteLook.Contrast(SiteLook.Mark(accent, light: true), "#ffffff") >= 3);
        Assert.True(SiteLook.Contrast(SiteLook.Mark(accent, light: false), SiteLook.DarkSurface) >= 3);
        if (accent == SiteLook.DefaultAccent)
            Assert.Equal((accent, accent), (SiteLook.Mark(accent, light: true), SiteLook.Mark(accent, light: false)));
    }
}
