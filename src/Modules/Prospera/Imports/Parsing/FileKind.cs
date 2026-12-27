using System.Text;

namespace Prospera.Server.Imports.Parsing;

/// <summary>Tells the formats apart by how the file starts. The name only decides whether other text is taken as CSV.</summary>
public static class FileKind
{
    public static ImportFormat? Detect(string name, byte[] content)
    {
        ReadOnlySpan<byte> head = content.AsSpan(0, Math.Min(content.Length, 4096));
        if (head.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) head = head[3..];
        var start = Encoding.Latin1.GetString(head).TrimStart();
        if (start.Contains('\0') || start.StartsWith("%PDF", StringComparison.Ordinal)) return null;
        if (start.StartsWith("OFXHEADER", StringComparison.OrdinalIgnoreCase) || start.Contains("<OFX>", StringComparison.OrdinalIgnoreCase)) return ImportFormat.Ofx;
        if (start.StartsWith("!Type:", StringComparison.OrdinalIgnoreCase) || start.StartsWith("!Account", StringComparison.OrdinalIgnoreCase)
            || start.StartsWith("!Option:", StringComparison.OrdinalIgnoreCase))
        {
            return ImportFormat.Qif;
        }

        return Path.GetExtension(name).ToUpperInvariant() switch
        {
            ".CSV" => ImportFormat.Csv,
            ".TXT" or ".TSV" or "" when start.AsSpan().ContainsAny(',', '\t', ';') => ImportFormat.Csv,
            _ => null,
        };
    }
}
