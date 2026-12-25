using SkiaSharp;

namespace GmmPanel.Data;

// A map picture's small copy for list rows (MapPictures): 88x60, twice the size a row draws it, a few KB instead of the 50 to
// 100 of the full one. The picture's middle, cut to that shape, as WebP. tools/GameArt makes the same ones
public static class MapThumb
{
    public const int Width = 88, Height = 60;
    private const int MaxPixels = 50_000_000;   // A picture this big would need 200 MB to open: left as it is

    // False: not a picture that can be read. Written beside it first, so a page never gets half a file
    public static bool Write(string source, string target)
    {
        // Read whole and let go of, so the owner can replace or delete the picture meanwhile (Windows locks an open file)
        using SKData file = Read(source);
        using (var codec = SKCodec.Create(file))
            if (codec == null || (long)codec.Info.Width * codec.Info.Height > MaxPixels)
                return false;
        using SKBitmap? picture = SKBitmap.Decode(file);
        if (picture == null)
            return false;
        // The largest box of the wanted shape in the picture's middle
        int width = Math.Min(picture.Width, (int)Math.Round(picture.Height * (double)Width / Height)), height = Math.Min(picture.Height, (int)Math.Round(width * (double)Height / Width));
        int left = (picture.Width - width) / 2, top = (picture.Height - height) / 2;
        using var small = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(small))
        using (var image = SKImage.FromBitmap(picture))
        {
            canvas.Clear(SKColors.Transparent);
            // Steps through half sizes (mipmaps): shrinking this far in one go would leave jagged edges
            canvas.DrawImage(image, new SKRect(left, top, left + width, top + height), new SKRect(0, 0, Width, Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using SKData data = small.Encode(SKEncodedImageFormat.Webp, 82);
        string temp = target + ".tmp";
        using (FileStream written = File.Create(temp))
            data.SaveTo(written);
        File.Move(temp, target, overwrite: true);
        return true;
    }

    private static SKData Read(string source)
    {
        using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SKData.Create(stream);
    }
}
