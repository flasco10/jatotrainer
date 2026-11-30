using SkiaSharp;

namespace Jatotrainer.Core.Imaging;

/// <summary>
/// Image loading/saving on SkiaSharp, the engine Avalonia already ships, so no second image library is bundled.
/// (Replaced ImageSharp: 3.1.x has open security advisories and 3.2+ needs a paid license key to build.)
/// </summary>
public static class ImageFiles
{
    /// <summary>Decodes png/jpg/bmp/gif/webp. Throws InvalidDataException for anything unreadable.</summary>
    public static SKBitmap Load(string path)
        => SKBitmap.Decode(path) ?? throw new InvalidDataException($"Can't read the image {Path.GetFileName(path)}.");

    /// <summary>JPEG bytes; transparency is flattened onto black (JPEG has no alpha).</summary>
    public static byte[] EncodeJpeg(SKBitmap bitmap, int quality)
    {
        using var surface = SKSurface.Create(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawBitmap(bitmap, 0, 0);
        return EncodeJpeg(surface, quality);
    }

    public static byte[] EncodeJpeg(SKSurface surface, int quality)
    {
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }

    public static void SavePng(SKBitmap bitmap, string path)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    /// <summary>Width/height without decoding the pixels, or null if it isn't a readable image.</summary>
    public static (int Width, int Height)? Size(string path)
    {
        using var codec = SKCodec.Create(path);
        return codec is null ? null : (codec.Info.Width, codec.Info.Height);
    }
}
