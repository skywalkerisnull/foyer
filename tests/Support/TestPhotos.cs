using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SkiaSharp;

namespace Foyer.Tests;

/// <summary>Pictures made here, in code. Never anybody's real photo.</summary>
public static class TestPhotos
{
    /// <summary>In a photo's EXIF as the phone that took it.</summary>
    public const string Phone = "Sentinel Phone 9000";

    /// <summary>A bowl of dough, from above. Its top left corner is red, so which way up it is can be told.</summary>
    public static byte[] Dough(int width = 1600, int height = 1200, SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0xB9, 0x8F, 0x62));
        var (x, y, r) = (width / 2f, height / 2f, Math.Min(width, height) * .42f);
        using var paint = new SKPaint { IsAntialias = true };
        void Round(SKColor colour, float size, float dx = 0, float dy = 0)
        {
            paint.Color = colour;
            canvas.DrawCircle(x + (dx * r), y + (dy * r), size * r, paint);
        }

        Round(new(0x5B, 0x6E, 0x7A), 1);
        Round(new(0x8F, 0xA3, 0xAE), .93f);
        foreach (var (dx, dy, size) in new[] { (0f, 0f, .62f), (-.3f, .2f, .42f), (.32f, -.12f, .4f), (.1f, .34f, .38f), (-.18f, -.3f, .4f) }) Round(new(0xEE, 0xDD, 0xB8), size, dx, dy);
        foreach (var (dx, dy, size) in new[] { (-.2f, -.1f, .09f), (.24f, .15f, .12f), (.02f, .3f, .07f), (.3f, -.25f, .08f) }) Round(new(0xD9, 0xC2, 0x93), size, dx, dy);
        paint.Color = SKColors.Red;
        canvas.DrawRect(0, 0, width / 8f, height / 8f, paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>The same as a phone keeps it: where it was taken, when, by what, and turned as <paramref name="orientation"/> says.</summary>
    public static byte[] WithPlace(byte[] jpeg, short orientation = 1)
    {
        var tiff = new MemoryStream();
        void Two(int v) => tiff.Write([(byte)(v >> 8), (byte)v]);
        void Four(int v) { Two(v >> 16); Two(v & 0xFFFF); }
        void Entry(int tag, int type, int count, int value) { Two(tag); Two(type); Four(count); Four(value); }
        var phone = Encoding.ASCII.GetBytes(Phone + "\0");
        var when = "2026:12:30 18:04:05\0"u8.ToArray();
        // Big-endian, one directory of four things, then the one for GPS.
        tiff.Write("MM"u8); Two(42); Four(8);
        const int gps = 8 + 2 + (4 * 12) + 4, strings = gps + 2 + (4 * 12) + 4;
        Two(4);
        Entry(0x0110, 2, phone.Length, strings);
        Entry(0x0112, 3, 1, orientation << 16);
        Entry(0x0132, 2, when.Length, strings + phone.Length);
        Entry(0x8825, 4, 1, gps);
        Four(0);
        var numbers = strings + phone.Length + when.Length;
        Two(4);
        Entry(1, 2, 2, 'S' << 24);
        Entry(2, 5, 3, numbers);
        Entry(3, 2, 2, 'E' << 24);
        Entry(4, 5, 3, numbers + 24);
        Four(0);
        tiff.Write(phone);
        tiff.Write(when);
        foreach (var n in new[] { 27, 28, 12, 153, 1, 30 }) { Four(n); Four(1); }
        byte[] exif = [.. "Exif\0\0"u8, .. tiff.ToArray()];
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)(exif.Length + 2));
        return [0xFF, 0xD8, 0xFF, 0xE1, .. length, .. exif, .. jpeg.AsSpan(2)];
    }

    /// <summary>A few hundred bytes that say they're a picture tens of thousands wide.</summary>
    public static byte[] Bomb(int side = 60000)
    {
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string name, byte[] data)
        {
            var four = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
            file.Write(four);
            byte[] body = [.. Encoding.ASCII.GetBytes(name), .. data];
            file.Write(body);
            BinaryPrimitives.WriteUInt32BigEndian(four, Crc(body));
            file.Write(four);
        }

        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, side);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), side);
        (head[8], head[9]) = (8, 2);
        Chunk("IHDR", head);
        using (var packed = new MemoryStream())
        {
            using (var zip = new ZLibStream(packed, CompressionLevel.SmallestSize, true)) zip.Write(new byte[100_000]);
            Chunk("IDAT", packed.ToArray());
        }

        Chunk("IEND", []);
        return file.ToArray();
    }

    /// <summary>What an iPhone keeps, as far as its first bytes say.</summary>
    public static byte[] Heic() => [0, 0, 0, 24, .. "ftypheic"u8, 0, 0, 0, 0, .. "mif1heic"u8, .. new byte[200]];

    /// <summary>The name of every segment in a JPEG before its pixels.</summary>
    public static IReadOnlyList<byte> Segments(byte[] jpeg)
    {
        var all = new List<byte>();
        for (var at = 2; jpeg[at] == 0xFF && jpeg[at + 1] != 0xDA; at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2))) all.Add(jpeg[at + 1]);
        return all;
    }

    private static uint Crc(ReadOnlySpan<byte> of)
    {
        var crc = uint.MaxValue;
        foreach (var b in of)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }

        return ~crc;
    }
}
