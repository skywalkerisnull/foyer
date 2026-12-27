using System.Text;

namespace Feeding.Module;

/// <summary>A table as a spreadsheet opens it.</summary>
internal static class Csv
{
    public const string ContentType = "text/csv";

    /// <summary>In UTF-8, with the mark Excel knows it by.</summary>
    public static byte[] Of(IEnumerable<string> columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        var text = new StringBuilder("\uFEFF");
        foreach (var row in rows.Prepend([.. columns])) text.AppendJoin(',', row.Select(Cell)).Append("\r\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static string Cell(string words)
    {
        // Words someone typed are never worked out as a sum. A figure below zero is still a figure.
        if (words.Length > 0 && words[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !double.TryParse(words, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) words = "'" + words;
        return words.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{words.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : words;
    }
}
