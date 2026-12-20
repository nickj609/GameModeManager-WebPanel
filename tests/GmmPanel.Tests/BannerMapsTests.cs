using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// The profile banner's Maps group: the maps the servers run that have a wide picture, and a pick saved as "map:<name>"
public sealed class BannerMapsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public BannerMapsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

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

        var choices = BannerMaps.Choices(new[] { status }, pictures);

        Assert.Equal(new[] { ("de_dust2", "Dust II", "/maps/de_dust2.wide.jpg") }, choices);
    }

    [Theory]
    [InlineData("map:de_dust2", "de_dust2")]
    [InlineData("map:", null)]
    [InlineData("pattern:dots", null)]
    [InlineData("", null)]
    public void FindsTheMapOfAPick(string pick, string? map) => Assert.Equal(map, BannerMaps.Find(pick));
}
