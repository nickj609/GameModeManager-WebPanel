using System.Text.Json;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Pages;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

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
}
