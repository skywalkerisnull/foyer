using System.Text.Json;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Feeds;

/// <summary>A payment in a fetch, as the bank signs it.</summary>
/// <param name="Line">What it is called on the page and in what is ticked there. It stays the same when a later fetch takes the place of a waiting one.</param>
/// <param name="IsGone">An earlier fetch had it while somebody was looking, and this one doesn't.</param>
/// <param name="IsDisputed">It says two things about which way its money went.</param>
/// <param name="Category">The provider's own word for the kind of payment.</param>
internal sealed record FeedLine(int Line, string Id, DateOnly Date, long Cents, string Words, bool IsGone = false, bool IsDisputed = false, string? Category = null);

/// <summary>What was fetched for one account, as an import made by a feed holds it while it waits: encrypted, as a file's contents are.</summary>
/// <param name="From">The first day it is an answer for.</param>
/// <param name="To">The last.</param>
/// <param name="IsWhole">Whether it is all there was.</param>
/// <param name="Unread">A print of each payment that couldn't be read.</param>
/// <param name="CoversTo">How far the account is here whole once this is saved; null when it doesn't say.</param>
/// <param name="BalanceCents">What the bank says it comes to, as the bank signs it.</param>
/// <param name="BalanceOn">The bank's day that is from, at home; null when nobody says.</param>
/// <param name="Lines">The payments.</param>
/// <param name="HasLost">It lacks something that the fetch it takes the place of had, for the first time. That one isn't dropped for it: an answer can be short once.</param>
/// <param name="IsBelieved">Whether what it lacks counts for anything. The first time that something is missing it doesn't, and then the account isn't taken to be here whole.</param>
internal sealed record FeedContent(DateOnly From, DateOnly To, bool IsWhole, IReadOnlyList<string> Unread, DateOnly? CoversTo, long? BalanceCents, DateOnly? BalanceOn, IReadOnlyList<FeedLine> Lines,
    bool HasLost = false, bool IsBelieved = true)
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
            lines.Add(new(line, row.Id, row.Date, row.AmountCents, row.Description, IsDisputed: row.IsDisputed, Category: row.Category));
        }

        // One that comes under another id is still there.
        var said = lines.Select(Key).ToHashSet();
        var hasLost = read.IsWhole && before.Values.Any(l => !l.IsGone && !there.Contains(l.Id) && l.Date >= read.From && l.Date <= read.To && !said.Contains(Key(l)));

        lines.AddRange(before.Values.Where(l => !there.Contains(l.Id)).Select(l => l with { IsGone = true }));
        var content = new FeedContent(read.From, read.To, read.IsWhole, read.Unread ?? [], coversTo, balance, balanceOn, [.. lines.OrderBy(l => l.Line)]);
        return hasLost ? content.Lacking(isInPlaceOfOne: true) : content;

        static (DateOnly, long, string) Key(FeedLine l) => (l.Date, l.Cents, Transactions.MatchText.From(l.Words));
    }

    /// <summary>It, when something that was there isn't in it for the first time.</summary>
    public FeedContent Lacking(bool isInPlaceOfOne) => this with { CoversTo = null, IsBelieved = false, HasLost = isInPlaceOfOne };

    /// <summary>Whether there is any money in it, whose way round has to be known.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool HasAmounts => Lines.Any(l => !l.IsGone && l.Cents != 0);

    /// <summary>
    /// What the bank says the account held when a day was over, with money it holds above nothing, for the last such day it speaks for: the one before the balance's own. A balance is as of a moment, and is
    /// that day's closing one only when nothing here was made on the day it is from. Null otherwise, when nobody says when it is from, and when the fetch isn't all there was.
    /// </summary>
    public (long Cents, DateOnly On)? Closing(bool? balanceTurned) =>
        IsWhole && IsBelieved && Unread.Count == 0 && BalanceOn is { } at && To >= at && Lines.All(l => !l.IsGone && l.Date < at)
        && BalanceCents is { } cents and >= -Fields.MaxCents and <= Fields.MaxCents && (balanceTurned is not null || cents == 0) ? (balanceTurned == true ? -cents : cents, at.AddDays(-1)) : null;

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
            BalanceOn is { } on && rows.TrueForAll(r => r.Date < on) ? closing : null, IsWhole && Unread.Count == 0 ? closing - inIt : null);
        return ImportReader.Checked(file, today);
    }

    public string? IdOf(int line) => Lines.FirstOrDefault(l => l.Line == line)?.Id;
}
