using System.Buffers.Binary;
using System.Text.Json;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// The home screen's manifest: the site's own name, accent and icon, and the panel's own when it has none
public sealed class WebManifestTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public WebManifestTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TestFolder.Delete(_dir);

    private SiteTheme Theme(Action<SiteLook> look)
    {
        var store = new PanelStore(_dir);
        PanelData data = store.LoadForEdit();
        look(data.Site);
        store.Save(data);
        return new SiteTheme(store);
    }

    // The PNG signature and an IHDR header: all SquarePng reads
    private static void Png(SiteTheme theme, string file, int width, int height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        File.WriteAllBytes(Path.Combine(theme.Folder, file), bytes);
    }

    [Fact]
    public void AnUnbrandedPanelHasItsOwnNameAndCrosshair()
    {
        using var json = JsonDocument.Parse(WebManifest.Json(Theme(_ => { })));

        Assert.Equal("GameModeManager Panel", json.RootElement.GetProperty("name").GetString());
        Assert.Equal(WebManifest.DefaultShortName, json.RootElement.GetProperty("short_name").GetString());
        Assert.Equal(SiteLook.DefaultAccent, json.RootElement.GetProperty("theme_color").GetString());
        Assert.StartsWith("/img/favicon.svg", json.RootElement.GetProperty("icons")[0].GetProperty("src").GetString());
    }

    [Fact]
    public void ASiteUsesItsNameAccentAndSquarePng()
    {
        SiteTheme theme = Theme(look => { look.Name = "Example Community.gg"; look.Accent = "#3a7bd5"; look.Favicon = "favicon.png"; look.Logo = "logo.png"; });
        Png(theme, "favicon.png", 192, 192);
        Png(theme, "logo.png", 400, 120);   // Wide: not an icon

        using var json = JsonDocument.Parse(WebManifest.Json(theme));
        var icons = json.RootElement.GetProperty("icons");

        Assert.Equal("Example Community.gg", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("#3a7bd5", json.RootElement.GetProperty("theme_color").GetString());
        Assert.Equal(1, icons.GetArrayLength());
        Assert.Equal("192x192", icons[0].GetProperty("sizes").GetString());
        Assert.StartsWith("/branding/favicon.png?v=", icons[0].GetProperty("src").GetString());
        Assert.Equal(icons[0].GetProperty("src").GetString(), WebManifest.TouchIcon(theme));
    }

    [Theory]
    [InlineData("", WebManifest.DefaultShortName)]
    [InlineData("Example.gg", "Example.gg")]
    [InlineData("Examplegaming.gg", "Examplegaming.gg")]   // 13 characters without the ending: the device cuts it
    [InlineData("Exampleclan.net", "Exampleclan")]
    public void TheShortNameFitsUnderTheIcon(string name, string expected) => Assert.Equal(expected, WebManifest.ShortName(name));
}
