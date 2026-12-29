using System.Text.Json;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Feeds;

/// <summary>A payment in a fetch, as the bank signs it.</summary>
/// <param name="Line">What it is called on the page and in what is ticked there. It stays the same when a later fetch takes the place of a waiting one.</param>
/// <param name="IsGone">An earlier fetch had it while somebody was looking, and this one doesn't.</param>
internal sealed record FeedLine(int Line, string Id, DateOnly Date, long Cents, string Words, bool IsGone = false);

/// <summary>What was fetched for one account, as an import made by a feed holds it while it waits: encrypted, as a file's contents are.</summary>
/// <param name="From">The first day it is an answer for.</param>
/// <param name="To">The last.</param>
/// <param name="IsWhole">Whether it is all there was.</param>
/// <param name="Unreadable">How many payments couldn't be read.</param>
/// <param name="CoversTo">How far the account is here whole once this is saved; null when it doesn't say.</param>
/// <param name="BalanceCents">What the bank says it comes to, as the bank signs it.</param>
/// <param name="BalanceOn">The bank's day that is from, at home; null when nobody says.</param>
/// <param name="Lines">The payments.</param>
internal sealed record FeedContent(DateOnly From, DateOnly To, bool IsWhole, int Unreadable, DateOnly? CoversTo, long? BalanceCents, DateOnly? BalanceOn, IReadOnlyList<FeedLine> Lines)
{
    public const string Gone = "The bank no longer shows this one.";

    /// <param name="waiting">The fetch that waits, whose place this one takes: what is ticked there goes by its lines.</param>
    public static FeedContent Of(FeedRead read, DateOnly? coversTo, long? balance, DateOnly? balanceOn, FeedContent? waiting)
    {
        var before = waiting?.Lines.DistinctBy(l => l.Id).ToDictionary(l => l.Id, StringComparer.Ordinal) ?? [];
        var next = 1 + (waiting?.Lines.Select(l => l.Line).DefaultIfEmpty().Max() ?? 0);
        var lines = new List<FeedLine>();
        var there = new HashSet<string>(StringComparer.Ordinal);
        // A payment dated outside the days that were asked for is another fetch's.
        foreach (var row in read.Rows.Where(r => r.Date >= read.From && r.Date <= read.To).OrderByDescending(r => r.Date))
        {
            // One id for two payments: only a person can say which is which, so both are kept and neither is gone by (see FeedPlan).
            var line = there.Add(row.Id) && before.TryGetValue(row.Id, out var same) ? same.Line : next++;
            lines.Add(new(line, row.Id, row.Date, row.AmountCents, row.Description));
        }

        lines.AddRange(before.Values.Where(l => !there.Contains(l.Id)).Select(l => l with { IsGone = true }));
        return new(read.From, read.To, read.IsWhole, read.Unreadable, coversTo, balance, balanceOn, [.. lines.OrderBy(l => l.Line)]);
    }

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this);

    public static FeedContent Read(byte[] bytes) => JsonSerializer.Deserialize<FeedContent>(bytes)!;

    /// <summary>It as a file, with money in positive, and without what a person said never to bring back.</summary>
    /// <param name="amountsTurned">Whether the bank signs its amounts the other way round. Until that's known they're as the bank signs them.</param>
    /// <param name="balanceTurned">The same of its balance, which has no say until it's known.</param>
    public ParsedFile ToFile(bool? amountsTurned, bool? balanceTurned, IReadOnlySet<string> leftOut, DateOnly today)
    {
        var rows = Lines.Where(l => !l.IsGone && !leftOut.Contains(l.Id)).Select(l => new ParsedRow(l.Line, l.Date, amountsTurned == true ? -l.Cents : l.Cents, l.Words, l.Id)).ToList();
        var closing = balanceTurned is { } turned && BalanceCents is { } cents ? turned ? -cents : cents : (long?)null;
        // What was made later than the balance isn't in it.
        var inIt = rows.Where(r => BalanceOn is null || r.Date <= BalanceOn).Sum(r => r.AmountCents);
        var file = new ParsedFile(rows, [.. Lines.Where(l => l.IsGone).Select(l => new ProblemRow(l.Line, Gone))],
            // It only says something of payments made on a day that it has whole.
            BalanceOn is { } on && rows.TrueForAll(r => r.Date < on) ? closing : null, IsWhole && Unreadable == 0 ? closing - inIt : null);
        return ImportReader.Checked(file, today);
    }

    public string? IdOf(int line) => Lines.FirstOrDefault(l => l.Line == line)?.Id;
}
