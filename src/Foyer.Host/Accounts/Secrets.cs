using System.Security.Cryptography;
using System.Text;

namespace Foyer.Host.Accounts;

/// <summary>Codes that people read, write down and type: four groups of four, 80 random bits. No letter can be taken for a figure, and one typed for the other is read as it was meant.</summary>
internal static class TypedCode
{
    private const string Letters = "0123456789abcdefghjkmnpqrstvwxyz";
    public const int Length = 16;

    public static string New()
    {
        var random = RandomNumberGenerator.GetBytes(Length);
        return string.Join('-', random.Select(b => Letters[b & 31]).Chunk(4).Select(c => new string(c)));
    }

    /// <summary>As it was made, however it was typed. Null for what can't be one.</summary>
    public static string? Read(string? typed)
    {
        if (typed is not { Length: <= 60 }) return null;
        var read = new string([.. typed.Where(c => c is not ('-' or ' ')).Select(char.ToLowerInvariant).Select(c => c switch { 'o' => '0', 'i' or 'l' => '1', _ => c })]);
        return read.Length == Length && read.All(Letters.Contains) ? string.Join('-', read.Chunk(4).Select(c => new string(c))) : null;
    }
}

internal static class Hashes
{
    /// <summary>For what can't be guessed, or is good for nothing any more: it can be looked up by. A password or a code kept for years goes through Identity's hasher instead.</summary>
    public static byte[] Of(string purpose, string value) => SHA256.HashData(Encoding.UTF8.GetBytes(purpose + "\n" + value));
}
