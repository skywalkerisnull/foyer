using System.Globalization;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Recipes;

/// <summary>
/// What ingredient lines already in the recipes would become if they were read again now, for someone to look over: nothing is changed.
/// <c>tools/Mise.ReadAgain</c> puts it on the command line. Pure.
/// </summary>
public static class ReadAgain
{
    /// <summary>A line that would read differently.</summary>
    public sealed record Change(string Recipe, string Line, string Was, string Now);

    /// <summary>Each line that would change, and how many were looked at.</summary>
    /// <param name="rows">Either a line as written, told against how it read before second measures; or, with tabs between, what's stored:
    /// recipe, original_text, quantity, unit, name, note, as PostgreSQL's COPY writes them.</param>
    public static (IReadOnlyList<Change> Changes, int Lines) Look(IEnumerable<string> rows)
    {
        var changes = new List<Change>();
        var lines = 0;
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row)) continue;
            var cells = row.Split('\t').Select(Unescaped).ToArray();
            if (cells.Length is not (1 or 6)) throw new FormatException($"Line {lines + 1} has {cells.Length} columns, not 1 or 6.");
            lines++;
            Ingredient was;
            if (cells.Length == 1)
            {
                was = IngredientParser.Parse(cells[0], seconds: false);
            }
            else
            {
                was = new Ingredient { OriginalText = cells[1], Unit = cells[3], Name = cells[4], Note = cells[5] };
                if (cells[2].Length > 0) was.Quantity = double.Parse(cells[2], CultureInfo.InvariantCulture);
            }

            var text = IngredientParser.LineOf(was);
            var now = IngredientParser.Parse(text);
            if (Told(was) is var before && Told(now) is var after && before != after) changes.Add(new(cells.Length == 1 ? "" : cells[0], text, before, after));
        }

        return (changes, lines);
    }

    /// <summary>"3 g · 1 tsp | dry yeast | note: sifted", to the last digit kept.</summary>
    private static string Told(Ingredient i)
    {
        static string Exact(double q) => Math.Round((decimal)q, 4).ToString("0.####", CultureInfo.InvariantCulture);
        var amount = i.HasQuantity ? $"{Exact(i.Quantity)} {i.Unit}".Trim() : "no amount";
        if (i.HasSecondQuantity) amount += $" · {Exact(i.SecondQuantity)} {i.SecondUnit}";
        return $"{amount} | {i.Name}{(i.Note.Length > 0 ? $" | note: {i.Note}" : "")}";
    }

    private static string Unescaped(string cell) =>
        cell == @"\N" ? "" : cell.Replace(@"\t", "\t", StringComparison.Ordinal).Replace(@"\n", " ", StringComparison.Ordinal).Replace(@"\\", @"\", StringComparison.Ordinal);
}
