using System.Net;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// What the panel promises about people (the Privacy page, the FAQ), read from its real pages: who sees a hidden profile's
// name, and what staff read about someone who never played on their servers
[Collection(AloneCollection.Name)]
public sealed class PrivacyTests(PanelApp app) : IClassFixture<PanelApp>
{
    private const string Penny = PanelApp.Player, Name = "Penny Player";   // Played on Alpha

    [Fact]
    public async Task AHiddenProfileSaysOnlyThatItsPrivate()
    {
        string address = $"/u/{Penny}";
        Assert.Contains(Name, await app.Visitor.ReadAsync(address));
        app.Get<UserPrefs>().SetHidden(Penny, true);
        // Everything the page sends counts: the title, the link preview, the picture's letter, the search box and the breadcrumbs
        foreach (string? person in new[] { null, PanelApp.ModBeta })
        {
            string page = await app.As(person).ReadAsync(address);
            Assert.Contains("<h1 class=\"\">Private profile</h1>", page.Replace("<h1>", "<h1 class=\"\">"));
            Assert.Contains("<title>Private profile", page);
            Assert.Contains(">?</span>", page);
            Assert.DoesNotContain("Penny", page);
        }
        // Staff who read player history on a server they played on, and themselves
        foreach (string person in new[] { PanelApp.ModAlpha, PanelApp.AdminAlpha, PanelApp.Owner })
        {
            string page = await app.As(person).ReadAsync(address);
            Assert.Contains($">{Name}</h1>", page);
            Assert.Contains("hidden-tag", page);
            Assert.Contains("<title>Private profile", page);
        }
        Assert.Contains($">{Name}</h1>", await app.As(Penny).ReadAsync(address));
    }

    [Fact]
    public async Task AHiddenProfilesLoadoutsArentThere()
    {
        const string Someone = PanelApp.ModBeta;
        var loadouts = app.Get<Loadouts>();
        Assert.True(loadouts.Add(Someone, "Reds", new() { new(7, "t", 44, "0.1", "1", "", false, "AK-47 | Example", "", "") }));
        string address = $"/u/{Someone}/loadout/{loadouts.Of(Someone)[0].Id}";
        Assert.Equal(HttpStatusCode.OK, (await app.Visitor.GetAsync(address)).StatusCode);
        app.Get<UserPrefs>().SetHidden(Someone, true);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Visitor.GetAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.As(Someone).GetAsync(address)).StatusCode);
    }
}
