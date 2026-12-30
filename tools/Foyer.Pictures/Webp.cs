using System.Buffers.Binary;
using System.Text;

namespace Foyer.Pictures;

/// <summary>A WebP file with the picture in it and nothing else: no colour profile, and nothing about where or how it was made.</summary>
internal static class Webp
{
    public static byte[] Bare(byte[] file)
    {
        using var bare = new MemoryStream();
        bare.Write(file, 0, 12);
        for (var at = 12; at + 8 <= file.Length;)
        {
            var name = Encoding.ASCII.GetString(file, at, 4);
            var length = 8 + BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 4));
            length = Math.Min(length + length % 2, file.Length - at);
            if (name is not ("ICCP" or "EXIF" or "XMP "))
            {
                var chunk = file.AsSpan(at, length).ToArray();
                // The bits that say those three are there.
                if (name == "VP8X") chunk[8] &= 0b1101_0011;
                bare.Write(chunk);
            }

            at += length;
        }

        var bytes = bare.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
        return bytes;
    }
}
