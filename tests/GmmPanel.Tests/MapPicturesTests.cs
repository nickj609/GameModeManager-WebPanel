using GmmPanel.Data;
using SkiaSharp;

namespace GmmPanel.Tests;

// Map pictures' addresses carry the file's version, so they can be kept for good, and list rows take the small copy while it's
// as new as its picture, made here when there's none
public sealed class MapPicturesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    private readonly MapPictures _pictures;
    private readonly FakeTime _time = new();

    public MapPicturesTests()
    {
        Directory.CreateDirectory(_dir);
        _pictures = new MapPictures(new PanelStore(_dir), time: _time);
    }

    // A small copy still being made would hold the folder
    public void Dispose()
    {
        _pictures.Making.Wait();
        TestFolder.Delete(_dir);
    }

    private string Write(string file, DateTime at)
    {
        string path = Path.Combine(_pictures.Folder, file);
        File.WriteAllBytes(path, new byte[] { 1 });
        File.SetLastWriteTimeUtc(path, at);
        return path;
    }

    [Fact]
    public void AnAddressChangesWithItsPicture()
    {
        string path = Write("de_dust2.jpg", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

        string? first = _pictures.UrlFor("de_dust2");
        Assert.Equal($"/maps/de_dust2.jpg?v={MapPictures.Version(path)}", first);

        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc));   // A new picture under the same name
        Assert.NotEqual(first, _pictures.UrlFor("de_dust2"));
        Assert.Null(_pictures.UrlFor("de_nuke"));
        Assert.Null(_pictures.UrlFor("../de_dust2"));
    }

    [Fact]
    public void ARowTakesTheSmallCopyWithTheFullOneForSharpScreens()
    {
        var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Write("de_dust2.jpg", at);
        Assert.Equal(new MapPictures.Picture(_pictures.UrlFor("de_dust2")!, null), _pictures.RowPicture("de_dust2"));   // No small copy yet

        Write("de_dust2.thumb.webp", at.AddSeconds(1));
        var row = _pictures.RowPicture("de_dust2")!;
        string thumb = _pictures.UrlFor("de_dust2.thumb")!;
        Assert.Equal(thumb, row.Src);
        Assert.Equal($"{thumb} 88w, {_pictures.UrlFor("de_dust2")} 512w", row.SrcSet);
        Assert.Null(_pictures.RowPicture("de_nuke"));
    }

    // A picture copied in or uploaded after GameArt made the small copy: the row shows the picture, not the old copy
    [Fact]
    public void AnOlderSmallCopyIsLeftOut()
    {
        var at = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Write("de_dust2.thumb.webp", at);
        Write("de_dust2.png", at.AddHours(1));

        Assert.Null(_pictures.RowPicture("de_dust2")!.SrcSet);
        Assert.StartsWith("/maps/de_dust2.png?v=", _pictures.RowPicture("de_dust2")!.Src);
    }

    private static void Paint(string path, int width, int height, SKEncodedImageFormat format)
    {
        using var picture = new SKBitmap(width, height);
        picture.Erase(SKColors.Teal);
        using SKData data = picture.Encode(format, 90);
        File.WriteAllBytes(path, data.ToArray());
    }

    // A page with every map's picture reads the folder once a minute, whoever asks. A new picture shows by then, and one the panel
    // saved itself at once
    [Fact]
    public void ThePicturesAreListedOnceAMinute()
    {
        Write("de_dust2.jpg", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        MapPictures.Listing first = _pictures.Listed();
        Assert.Equal(_pictures.UrlFor("de_dust2"), first.UrlFor("de_dust2"));
        Assert.Null(first.UrlFor("de_nuke"));
        Assert.Null(first.UrlFor(null));
        Assert.Null(first.UrlFor(""));

        Paint(Path.Combine(_pictures.Folder, "de_nuke.wide.jpg"), 1280, 720, SKEncodedImageFormat.Jpeg);
        Write("de_dust2.png", new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc));
        Write("not a map.jpg", new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc));
        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.Same(first, _pictures.Listed());
        _time.Advance(TimeSpan.FromSeconds(1));
        var asked = new MapPictures.Listing[16];
        Parallel.For(0, asked.Length, i => asked[i] = _pictures.Listed());
        MapPictures.Listing second = Assert.Single(asked.Distinct());   // Read once for all who ask at the same time
        Assert.NotSame(first, second);
        Assert.Equal(_pictures.UrlFor("de_dust2"), second.UrlFor("de_dust2"));   // The same of two types
        Assert.Contains(".png", second.UrlFor("de_dust2"));
        Assert.Equal(_pictures.BannerFor("de_nuke"), second.BannerFor("de_nuke"));
        Assert.Equal(_pictures.WideFor("de_nuke"), second.WideFor("de_nuke"));
        Assert.NotNull(second.BannerFor("de_nuke"));
        Assert.Null(second.UrlFor("not a map"));   // As its address would be a 404

        _pictures.Changed();
        Assert.NotSame(second, _pictures.Listed());
        Directory.Delete(_pictures.Folder, recursive: true);
        _pictures.Changed();
        Assert.Null(_pictures.Listed().UrlFor("de_dust2"));
        Directory.CreateDirectory(_pictures.Folder);
    }

    // A mode's banner is as wide as the page, so a Workshop map with only its small Steam preview has none, until a large one comes
    [Fact]
    public void ABannerIsNeverASmallPicture()
    {
        string wide = Path.Combine(_pictures.Folder, "de_nuke.wide.jpg");
        Assert.Null(_pictures.BannerFor("de_nuke"));
        File.WriteAllBytes(wide, [1]);
        File.SetLastWriteTimeUtc(wide, DateTime.UtcNow.AddHours(-2));
        Assert.Null(_pictures.BannerFor("de_nuke"));
        Paint(wide, 640, 360, SKEncodedImageFormat.Jpeg);
        File.SetLastWriteTimeUtc(wide, DateTime.UtcNow.AddHours(-1));
        Assert.Null(_pictures.BannerFor("de_nuke"));
        Assert.NotNull(_pictures.WideFor("de_nuke"));
        Paint(wide, 1280, 720, SKEncodedImageFormat.Jpeg);
        Assert.Equal(_pictures.WideFor("de_nuke"), _pictures.BannerFor("de_nuke"));
    }

    // An upload or a copied file: its small copy is made the first time a list shows it, and again for a newer picture
    [Theory]
    [InlineData("de_nuke.jpg", 1920, 1080, SKEncodedImageFormat.Jpeg)]
    [InlineData("de_nuke.png", 300, 900, SKEncodedImageFormat.Png)]
    [InlineData("de_nuke.webp", 40, 20, SKEncodedImageFormat.Webp)]
    public async Task ASmallCopyIsMadeWhenThereIsNone(string file, int width, int height, SKEncodedImageFormat format)
    {
        string path = Path.Combine(_pictures.Folder, file), thumb = Path.Combine(_pictures.Folder, "de_nuke.thumb.webp");
        Paint(path, width, height, format);

        Assert.Null(_pictures.RowPicture("de_nuke")!.SrcSet);   // The first list doesn't wait for it
        await _pictures.Making;
        Assert.StartsWith("/maps/de_nuke.thumb.webp?v=", _pictures.RowPicture("de_nuke")!.Src);
        using (SKBitmap small = SKBitmap.Decode(thumb))
            Assert.Equal((MapThumb.Width, MapThumb.Height), (small.Width, small.Height));
        Assert.Empty(Directory.GetFiles(_pictures.Folder, "*.tmp"));

        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));   // A newer picture under the same name
        DateTime before = File.GetLastWriteTimeUtc(thumb);
        Assert.Null(_pictures.RowPicture("de_nuke")!.SrcSet);
        await _pictures.Making;
        Assert.True(File.GetLastWriteTimeUtc(thumb) >= before);
    }

    // A file that isn't a picture is tried once, and the list keeps the file as it is
    [Fact]
    public async Task AFileThatIsNoPictureGetsNoSmallCopy()
    {
        Write("de_nuke.jpg", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Null(_pictures.RowPicture("de_nuke")!.SrcSet);
        Task first = _pictures.Making;
        await first;
        Assert.Null(_pictures.RowPicture("de_nuke")!.SrcSet);
        Assert.Same(first, _pictures.Making);
        Assert.False(File.Exists(Path.Combine(_pictures.Folder, "de_nuke.thumb.webp")));
    }
}
