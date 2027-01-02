using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Foyer.Tests;

/// <summary>An authenticator app.</summary>
public static class AppCodes
{
    /// <summary>What an app shows now, or so many half minutes from now (RFC 6238).</summary>
    public static string Show(string key, int from)
    {
        var (bytes, held, bits) = (new List<byte>(), 0, 0);
        foreach (var c in key)
        {
            (held, bits) = (held << 5 | "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c, StringComparison.Ordinal), bits + 5);
            if (bits < 8) continue;
            bits -= 8;
            bytes.Add((byte)(held >> bits));
            held &= (1 << bits) - 1;
        }

        var step = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(step, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30) + from);
#pragma warning disable CA5350 // What the apps use.
        var hash = HMACSHA1.HashData(bytes.ToArray(), step);
#pragma warning restore CA5350
        return ((BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 15)) & int.MaxValue) % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }
}
