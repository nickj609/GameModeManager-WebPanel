using System.Text.Json;
using GmmPanel.Data;
using GmmPanel.Pages;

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
        Assert.Equal("Community", store.LoadForEdit().MenuName);

        Assert.NotNull(store.AddServer("Surf", "Surf EU"));
        Assert.Null(store.AddServer("surf", "Another"));   // Taken (any case): its token stays
        ServerEntry surf = Assert.Single(store.LoadForEdit().Servers);
        Assert.Equal("Surf EU", surf.DisplayName);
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
