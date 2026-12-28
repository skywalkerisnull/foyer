namespace Tablinum.Things;

/// <summary>
/// What an uploaded file is, by what's in it: never by its name or by what the browser said. Only these are kept, and none of them is
/// something a browser runs as a page.
/// </summary>
public static class PaperFiles
{
    public const string Pdf = "application/pdf";

    /// <summary>"That file is bigger than 10 MB."</summary>
    public static string TooBig(int most) => $"That file is bigger than {Web.Text.Size(most)}.";

    /// <summary>Null when it isn't one we keep.</summary>
    public static string? TypeOf(ReadOnlySpan<byte> content) =>
        content.StartsWith("%PDF-"u8) ? Pdf
        : content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : content.Length >= 12 && content.StartsWith("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;

    /// <summary>Its name on a phone or computer: ours, with the ending that goes with what it is.</summary>
    public static string FileName(string name, string type)
    {
        var plain = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '(' or ')' ? c : '-')]).Trim(' ', '-');
        return (plain.Length == 0 ? "paper" : plain) + type switch { Pdf => ".pdf", "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp", _ => ".bin" };
    }
}
