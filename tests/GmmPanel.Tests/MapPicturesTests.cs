using GmmPanel.Data;

namespace GmmPanel.Tests;

// Map pictures' addresses carry the file's version, so they can be kept for good, and list rows take GameArt's small copy
// while it's as new as its picture
public sealed class MapPicturesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public MapPicturesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => TestFolder.Delete(_dir);

    private string Write(MapPictures pictures, string file, DateTime at)
    {
        string path = Path.Combine(pictures.Folder, file);
        File.WriteAllBytes(path, new byte[] { 1 });
        File.SetLastWriteTimeUtc(path, at);
        return path;
    }

    [Fact]
    public void AnAddressChangesWithItsPicture()
    {
        var pictures = new MapPictures(new PanelStore(_dir));
        string path = Write(pictures, "de_dust2.jpg", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

        string? first = pictures.UrlFor("de_dust2");
        Assert.Equal($"/maps/de_dust2.jpg?v={MapPictures.Version(path)}", first);

        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc));   // A new picture under the same name
        Assert.NotEqual(first, pictures.UrlFor("de_dust2"));
        Assert.Null(pictures.UrlFor("de_nuke"));
        Assert.Null(pictures.UrlFor("../de_dust2"));
    }

    [Fact]
    public void ARowTakesTheSmallCopyWithTheFullOneForSharpScreens()
    {
        var pictures = new MapPictures(new PanelStore(_dir));
        var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Write(pictures, "de_dust2.jpg", at);
        Assert.Equal(new MapPictures.Picture(pictures.UrlFor("de_dust2")!, null), pictures.RowPicture("de_dust2"));   // No small copy yet

        Write(pictures, "de_dust2.thumb.webp", at.AddSeconds(1));
        var row = pictures.RowPicture("de_dust2")!;
        string thumb = pictures.UrlFor("de_dust2.thumb")!;
        Assert.Equal(thumb, row.Src);
        Assert.Equal($"{thumb} 88w, {pictures.UrlFor("de_dust2")} 512w", row.SrcSet);
        Assert.Null(pictures.RowPicture("de_nuke"));
    }

    // A picture copied in or uploaded after GameArt made the small copy: the row shows the picture, not the old copy
    [Fact]
    public void AnOlderSmallCopyIsLeftOut()
    {
        var pictures = new MapPictures(new PanelStore(_dir));
        var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Write(pictures, "de_dust2.thumb.webp", at);
        Write(pictures, "de_dust2.png", at.AddHours(1));

        Assert.Null(pictures.RowPicture("de_dust2")!.SrcSet);
        Assert.StartsWith("/maps/de_dust2.png?v=", pictures.RowPicture("de_dust2")!.Src);
    }
}
