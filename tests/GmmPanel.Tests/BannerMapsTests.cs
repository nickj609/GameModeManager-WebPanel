using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// The profile banner's Maps group: the maps the servers run that have a wide picture, and a pick saved as "map:<name>"
public sealed class BannerMapsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public BannerMapsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TestFolder.Delete(_dir);

    [Fact]
    public void ListsRunMapsThatHaveAWidePicture()
    {
        var pictures = new MapPictures(new PanelStore(_dir));
        File.WriteAllBytes(Path.Combine(pictures.Folder, "de_dust2.wide.jpg"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(pictures.Folder, "de_mirage.png"), new byte[] { 1 });      // A card picture only
        File.WriteAllBytes(Path.Combine(pictures.Folder, "cs_office.wide.jpg"), new byte[] { 1 }); // Not run on any server
        var status = new StatusSnapshot
        {
            Map = new NamedItem { Name = "de_dust2", DisplayName = "Dust II" },
            Modes = new() { new ModeInfo { Name = "Casual", Maps = new() { "de_dust2", "de_mirage" } } }
        };

        var choices = BannerMaps.Choices(new[] { status }, pictures, Array.Empty<Background>());

        Assert.Equal(new[] { ("map:de_dust2", "Dust II", pictures.WideFor("de_dust2")!) }, choices);
        Assert.StartsWith("/maps/de_dust2.wide.jpg?v=", choices[0].Url);
    }

    // A picture the site uploaded for a map is that map's one entry, and the upload isn't listed again with the others
    [Fact]
    public void AMapsUploadShowsOnceInItsPlace()
    {
        var pictures = new MapPictures(new PanelStore(_dir));
        File.WriteAllBytes(Path.Combine(pictures.Folder, "de_dust2.wide.jpg"), new byte[] { 1 });
        var status = new StatusSnapshot { Map = new NamedItem { Name = "de_dust2", DisplayName = "Dust II" }, Modes = new() { new ModeInfo { Maps = new() { "de_mirage" } } } };
        var uploads = new[]
        {
            new Background("b1", "Dust at night", "/backgrounds/de_dust2.jpg", "still", "de_dust2", false),
            new Background("b2", "Mirage", "/backgrounds/de_mirage.jpg", "still", "de_mirage", false),   // No wide picture: the upload is enough
            new Background("b3", "Logo", "/backgrounds/logo.jpg", "still", "logo", false)
        };

        var choices = BannerMaps.Choices(new[] { status }, pictures, uploads);

        Assert.Equal(new[] { ("b1", "Dust at night", "/backgrounds/de_dust2.jpg"), ("b2", "Mirage", "/backgrounds/de_mirage.jpg") }, choices);
        Assert.Equal(new HashSet<string> { "b1", "b2" }, BannerMaps.MapUploads(new[] { status }, uploads));
    }

    [Theory]
    [InlineData("map:de_dust2", "de_dust2")]
    [InlineData("map:", null)]
    [InlineData("pattern:dots", null)]
    [InlineData("", null)]
    public void FindsTheMapOfAPick(string pick, string? map) => Assert.Equal(map, BannerMaps.Find(pick));
}
