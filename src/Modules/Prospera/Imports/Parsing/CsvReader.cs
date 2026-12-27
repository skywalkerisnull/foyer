using System.Text;

namespace Prospera.Server.Imports.Parsing;

/// <summary>One record of a CSV file: its cells, or the reason it has none.</summary>
internal readonly record struct CsvRecord(int Line, IReadOnlyList<string> Cells, string? Problem)
{
    /// <summary>The trimmed cell, or empty when the record is too short.</summary>
    public string Cell(int? column) => column is { } c && c >= 0 && c < Cells.Count ? Cells[c].Trim() : "";
}

/// <summary>
/// Splits CSV text into records, passing over blank ones. A record is bounded in length, lines and cells, so a quote that is never
/// closed costs one row instead of the rest of the file, and reading on from the next line stays cheap.
/// </summary>
internal static class CsvReader
{
    private const int MaxRecordLength = 10_000;
    private const int MaxRecordLines = 20;
    private const int MaxCells = 200;

    public static IEnumerable<CsvRecord> Read(string text)
    {
        var separator = SeparatorOf(text);
        var line = 1;
        var at = 0;
        while (at < text.Length)
        {
            if (text[at] is '\r' or '\n')
            {
                // A file of nothing but blank lines costs nothing.
                SkipLineBreak(text, ref at, ref line);
                continue;
            }

            var start = at;
            var startLine = line;
            var cells = new List<string>();
            var problem = ReadRecord(text, separator, cells, ref at, ref line);
            if (problem is not null)
            {
                at = start;
                line = startLine;
                while (at < text.Length && text[at] is not ('\r' or '\n')) at++;
                SkipLineBreak(text, ref at, ref line);
                yield return new CsvRecord(startLine, [], problem);
            }
            else if (cells.Exists(c => !string.IsNullOrWhiteSpace(c)))
            {
                yield return new CsvRecord(startLine, cells, null);
            }
        }
    }

    private static string? ReadRecord(string text, char separator, List<string> cells, ref int at, ref int line)
    {
        var start = at;
        var startLine = line;
        var cell = new StringBuilder();
        var blank = true; // nothing in the cell but spaces: kept as it is read, since looking back at every quote takes quadratic time
        var quoted = false;
        while (true)
        {
            if (at - start > MaxRecordLength || line - startLine > MaxRecordLines) return quoted ? "A quote is never closed." : "The row is too long.";
            if (at >= text.Length)
            {
                if (quoted) return "A quote is never closed.";
                cells.Add(cell.ToString());
                return null;
            }

            var c = text[at];
            if (quoted)
            {
                if (c == '"')
                {
                    at++;
                    if (at < text.Length && text[at] == '"') at++;
                    else quoted = false;
                    if (!quoted) continue;
                    cell.Append('"');
                    blank = false;
                }
                else if (c is '\r' or '\n')
                {
                    SkipLineBreak(text, ref at, ref line);
                    cell.Append('\n');
                    blank = false;
                }
                else
                {
                    cell.Append(c);
                    blank &= c == ' ';
                    at++;
                }
            }
            else if (c == separator)
            {
                cells.Add(cell.ToString());
                if (cells.Count >= MaxCells) return "The row has too many columns.";
                cell.Clear();
                blank = true;
                at++;
            }
            else if (c is '\r' or '\n')
            {
                SkipLineBreak(text, ref at, ref line);
                cells.Add(cell.ToString());
                return null;
            }
            else
            {
                at++;
                if (c == '"' && blank)
                {
                    cell.Clear();
                    quoted = true;
                }
                else
                {
                    cell.Append(c);
                    blank &= c == ' ';
                }
            }
        }
    }

    private static void SkipLineBreak(string text, ref int at, ref int line)
    {
        if (at >= text.Length) return;
        at += text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n' ? 2 : 1;
        line++;
    }

    /// <summary>A comma, unless the first line with anything on it has none and does have a tab or semicolon.</summary>
    private static char SeparatorOf(string text)
    {
        var first = text.AsSpan().TrimStart();
        var end = first.IndexOfAny('\r', '\n');
        if (end >= 0) first = first[..end];
        return first.Contains(',') ? ',' : first.Contains('\t') ? '\t' : first.Contains(';') ? ';' : ',';
    }
}
