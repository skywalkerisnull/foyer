using SkiaSharp;

namespace Mise.Server.Infrastructure;

/// <param name="Jpeg">Made here from the picture's pixels: nothing else that was in the file is in it.</param>
public sealed record MadePhoto(byte[] Jpeg, int Width, int Height);

/// <summary>
/// Reads a photo and makes it again (ADR-0012, ADR-0015). What it is comes from what's in it, never its name; how big it is comes from its first bytes, before any of it is unpacked; and only its pixels
/// go on, so where and when it was taken, and what took it, stay behind.
/// </summary>
public static class PhotoMaker
{
    /// <summary>A phone's largest. A JPEG is unpacked at a fraction of its size, so more fits than of the others.</summary>
    public const int MostPixels = 50_000_000, MostPixelsWhole = 25_000_000;

    private const int Quality = 85;

    // They're large once unpacked, so one at a time however many are cooking.
    private static readonly SemaphoreSlim Turn = new(1, 1);

    public static string TooBig(int most) => $"That photo is bigger than {most / (1024 * 1024)} MB. Choose a smaller one.";
    public const string NotAPhoto = "That isn't a photo Foyer can read. Choose a JPEG, PNG or WebP photo.";
    public const string Heic = "That's a HEIC photo, which Foyer can't read. Take it here instead, or save it as a JPEG first.";
    public const string TooManyPixels = "That photo is too large to open. Choose a smaller one.";

    /// <summary>The photo made again, or why not, for whoever chose it.</summary>
    /// <param name="side">The longest side it may have.</param>
    public static async Task<(MadePhoto? Photo, string? Problem)> ReadAsync(byte[] file, int side, CancellationToken ct)
    {
        if (IsHeic(file)) return (null, Heic);
        if (!IsKnown(file)) return (null, NotAPhoto);
        await Turn.WaitAsync(ct);
        try
        {
            return await Task.Run(() => Read(file, side), ct);
        }
        finally
        {
            Turn.Release();
        }
    }

    private static (MadePhoto?, string?) Read(byte[] file, int side)
    {
        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp) || codec.Info is not { Width: > 0, Height: > 0 } info) return (null, NotAPhoto);
        var jpeg = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        if ((long)info.Width * info.Height > (jpeg ? MostPixels : MostPixelsWhole)) return (null, TooManyPixels);

        // The smallest it can be unpacked at without losing anything that's kept.
        var size = new SKSizeI(info.Width, info.Height);
        if (jpeg && Math.Max(info.Width, info.Height) is var longest && longest > side) size = codec.GetScaledDimensions((float)side / longest);
        if (Math.Max(size.Width, size.Height) < Math.Min(side, Math.Max(info.Width, info.Height))) size = new(info.Width, info.Height);
        using var srgb = SKColorSpace.CreateSrgb();
        using var pixels = new SKBitmap();
        if (!pixels.TryAllocPixels(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul, srgb))) return (null, TooManyPixels);
        // One cut off part way isn't a photo of anything to be sure about.
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success) return (null, NotAPhoto);

        var turned = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (w, h) = turned ? (size.Height, size.Width) : (size.Width, size.Height);
        var scale = Math.Min(1f, (float)side / Math.Max(w, h));
        var (width, height) = (Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
        using var made = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, srgb));
        using (var canvas = new SKCanvas(made))
        using (var image = SKImage.FromBitmap(pixels))
        {
            canvas.Clear(SKColors.White);
            canvas.Scale((float)width / w, (float)height / h);
            canvas.Concat(Upright(codec.EncodedOrigin, w, h));
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        // Without a colour space it writes no profile, which can say what took it. The pixels are sRGB, as anything takes them to be.
        using var bare = new SKPixmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque), made.GetPixels(), made.RowBytes);
        using var encoded = bare.Encode(new SKJpegEncoderOptions(Quality));
        return encoded is null ? (null, NotAPhoto) : (new(encoded.ToArray(), width, height), null);
    }

    /// <summary>Turns it the way its camera was held (EXIF's eight).</summary>
    private static SKMatrix Upright(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => new(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new(0, -1, w, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new(0, -1, w, -1, 0, h, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new(0, 1, 0, -1, 0, h, 0, 0, 1),
        _ => SKMatrix.Identity,
    };

    private static bool IsKnown(ReadOnlySpan<byte> file) =>
        file.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])
        || file.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
        || (file.Length >= 12 && file.StartsWith("RIFF"u8) && file[8..12].SequenceEqual("WEBP"u8));

    private static bool IsHeic(ReadOnlySpan<byte> file) =>
        file.Length >= 12 && file[4..8].SequenceEqual("ftyp"u8) && (file[8..11].SequenceEqual("hei"u8) || file[8..11].SequenceEqual("hev"u8) || file[8..12].SequenceEqual("mif1"u8) || file[8..12].SequenceEqual("msf1"u8));
}
