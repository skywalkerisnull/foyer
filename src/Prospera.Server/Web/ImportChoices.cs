using System.Collections;
using System.Globalization;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>
/// The rows of a draft whose ticks aren't as they start: new ones left out, and possible duplicates added. They travel in the
/// page's address as a bit for each row, which stays short enough for the largest file. Rows count from 0, in the file's order,
/// and only mean something for the version of the draft they were chosen from.
/// </summary>
public sealed class ImportChoices(uint version)
{
    /// <summary>As many rows as a file may have.</summary>
    private const int MaxRows = 20_000;

    private readonly HashSet<int> leftOut = [];
    private readonly HashSet<int> added = [];

    public uint Version { get; } = version;

    public bool IsEmpty => leftOut.Count == 0 && added.Count == 0;

    public bool IsTicked(int index, ImportRowState state) => state switch
    {
        ImportRowState.New => !leftOut.Contains(index),
        ImportRowState.PossibleDuplicate => added.Contains(index),
        _ => false,
    };

    /// <summary>The choices in a page's address. Anything that can't be read counts as none.</summary>
    public static ImportChoices Of(IQueryCollection query)
    {
        var choices = new ImportChoices(uint.TryParse(query["v"], NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : 0);
        choices.leftOut.UnionWith(Unpack(query["out"]));
        choices.added.UnionWith(Unpack(query["add"]));
        return choices;
    }

    /// <summary>Takes in the ticks of the rows a form showed: <c>row</c> for each one ticked, and which were there to tick.</summary>
    public void Read(IFormCollection form)
    {
        var ticked = form["row"].Select(r => int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : -1).ToHashSet();
        foreach (var index in Unpack(form["shown_new"])) Set(leftOut, index, !ticked.Contains(index));
        foreach (var index in Unpack(form["shown_similar"])) Set(added, index, ticked.Contains(index));

        static void Set(HashSet<int> rows, int index, bool isIn)
        {
            if (isIn) rows.Add(index);
            else rows.Remove(index);
        }
    }

    /// <summary>The query of a page of the preview with these choices.</summary>
    public QueryString ToQuery(int page)
    {
        var query = new QueryBuilder();
        if (page > 1) query.Add("page", page.ToString(CultureInfo.InvariantCulture));
        if (!IsEmpty) query.Add("v", Version.ToString(CultureInfo.InvariantCulture));
        if (leftOut.Count > 0) query.Add("out", Pack(leftOut));
        if (added.Count > 0) query.Add("add", Pack(added));
        return query.ToQueryString();
    }

    /// <summary>Row numbers as bits, in base64 for addresses.</summary>
    public static string Pack(IReadOnlyCollection<int> rows)
    {
        if (rows.Count == 0) return "";
        var bits = new BitArray(rows.Max() + 1);
        foreach (var row in rows) bits[row] = true;
        var bytes = new byte[(bits.Length + 7) / 8];
        bits.CopyTo(bytes, 0);
        return WebEncoders.Base64UrlEncode(bytes);
    }

    public static IEnumerable<int> Unpack(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > (MaxRows / 6) + 8) return [];
        try
        {
            var bits = new BitArray(WebEncoders.Base64UrlDecode(text));
            return [.. Enumerable.Range(0, bits.Length).Where(i => bits[i])];
        }
        catch (FormatException)
        {
            return [];
        }
    }
}

/// <summary>A row of a preview with its place in the file and its tick.</summary>
/// <param name="CanPick">Whether it has a tick to change.</param>
public sealed record ImportPick(int Index, ImportRow Row, bool CanPick, bool IsTicked);

/// <summary>A draft's preview with the choices made on it: what confirming would save.</summary>
public sealed class ImportSelection
{
    public ImportSelection(ImportPreview preview, ImportChoices choices)
    {
        // The API names a row by its line. Some OFX files are all on one line, where a tick would stand for several rows.
        var shared = preview.Rows.CountBy(r => r.Line).Where(l => l.Value > 1).Select(l => l.Key).ToHashSet();
        Rows = [.. preview.Rows.Select((row, index) =>
        {
            var canPick = row.State is ImportRowState.New or ImportRowState.PossibleDuplicate && !shared.Contains(row.Line);
            return new ImportPick(index, row, canPick, canPick ? choices.IsTicked(index, row.State) : row.State == ImportRowState.New);
        })];
        HasRowsWithoutTicks = Rows.Any(r => !r.CanPick && r.Row.State is (ImportRowState.New or ImportRowState.PossibleDuplicate));
        var ticked = Rows.Where(r => r.IsTicked).ToList();
        TickedCount = ticked.Count;
        TickedCents = ticked.Sum(r => r.Row.AmountCents);
        BeforeOpening = ticked.Count(r => r.Row.BeforeOpening);
        Earliest = ticked.Count == 0 ? null : ticked.Min(r => new DateOnly(r.Row.Date.Year, r.Row.Date.Month, r.Row.Date.Day));
    }

    /// <summary>Every row, in the file's order.</summary>
    public IReadOnlyList<ImportPick> Rows { get; }

    /// <summary>Some rows share a line of the file, so they can't be chosen one by one.</summary>
    public bool HasRowsWithoutTicks { get; }
    public int TickedCount { get; }
    public long TickedCents { get; }
    /// <summary>How many ticked rows are before the account's opening date. Any at all need an earlier opening.</summary>
    public int BeforeOpening { get; }
    public DateOnly? Earliest { get; }

    public IEnumerable<int> IncludeLines => Rows.Where(r => r is { CanPick: true, IsTicked: true, Row.State: ImportRowState.PossibleDuplicate }).Select(r => r.Row.Line);

    public IEnumerable<int> ExcludeLines => Rows.Where(r => r is { CanPick: true, IsTicked: false, Row.State: ImportRowState.New }).Select(r => r.Row.Line);
}
