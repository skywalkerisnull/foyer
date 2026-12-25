using System.Text.RegularExpressions;
using Prospera.Forecasting;

namespace Prospera.Server.Recurring;

/// <summary>A transaction as the detector looks at it. Money in is positive.</summary>
/// <param name="Id">Which transaction it is, for the evidence. The detector itself doesn't use it.</param>
public sealed record Seen(Guid AccountId, DateOnly Date, long AmountCents, string MatchText, Guid Id = default);

/// <summary>Something that seems to come again and again.</summary>
/// <param name="Key">What the account's transactions were grouped by, so it can be dismissed for good.</param>
/// <param name="Text">Text that every transaction in the evidence contains, to recognise the next one by.</param>
/// <param name="Evidence">The transactions it comes from, oldest first.</param>
/// <param name="OtherAccountId">The account at the other end when it is a transfer.</param>
/// <param name="SameDay">How many just like it the latest day has. The evidence has one from each day, because an item is paid by one.</param>
public sealed record Suggestion(
    string Key, Guid AccountId, string Text, Frequency Frequency, long AmountCents, bool Varies, DateOnly NextDue, IReadOnlyList<Seen> Evidence, Guid? OtherAccountId = null, int SameDay = 1);

/// <summary>Finds likely recurring items by how steadily similar transactions come, and how alike their amounts are.</summary>
public static partial class RecurringDetector
{
    private const int FixedPercent = 5;
    private const int SteadyPercent = 25;

    /// <summary>How many days apart each frequency's transactions may be. Four-weekly comes first: monthly holds its range too.</summary>
    private static readonly (Frequency Frequency, int Shortest, int Longest)[] Ranges =
    [
        (Frequency.Weekly, 6, 8),
        (Frequency.Fortnightly, 12, 16),
        (Frequency.FourWeekly, 26, 30),
        (Frequency.Monthly, 27, 34),
        (Frequency.Quarterly, 85, 98),
        (Frequency.HalfYearly, 175, 190),
        (Frequency.Yearly, 351, 379),
    ];

    /// <summary>What is likely among transactions that aren't transfers.</summary>
    public static IReadOnlyList<Suggestion> Suggest(IReadOnlyList<Seen> history) =>
        [.. history.GroupBy(s => (s.AccountId, Key: KeyOf(s.MatchText))).Where(g => g.Key.Key.Length > 0)
            .Select(g => Look([.. g], g.Key.Key, null)).OfType<Suggestion>()];

    /// <summary>
    /// What is likely among confirmed transfers, each seen from one of its accounts, whatever their descriptions. Where all those
    /// between two accounts aren't steady, extra ones may hide a steady one, so they are looked at by description.
    /// </summary>
    public static IReadOnlyList<Suggestion> SuggestTransfers(IReadOnlyList<(Guid OtherAccountId, Seen Seen)> history) =>
        [.. history.GroupBy(t => (t.Seen.AccountId, t.OtherAccountId))
            .SelectMany(g =>
            {
                var (key, other) = ($"TRANSFER {g.Key.OtherAccountId}", g.Key.OtherAccountId);
                return Look([.. g.Select(t => t.Seen)], key, other) is { } steady
                    ? [steady]
                    : g.GroupBy(t => KeyOf(t.Seen.MatchText)).Where(d => d.Key.Length > 0).Select(d => Look([.. d.Select(t => t.Seen)], $"{key} {d.Key}", other)).OfType<Suggestion>();
            })];

    /// <summary>A description without what changes from one to the next: numbers of three digits or more.</summary>
    public static string KeyOf(string matchText) => Transactions.MatchText.From(LongNumbers().Replace(matchText, ""));

    private static Suggestion? Look(List<Seen> all, string key, Guid? otherAccountId)
    {
        // Two phone plans at one price are charged as two of the same on one day. Each is an item of its own.
        var group = all.DistinctBy(s => (s.Date, s.AmountCents)).OrderBy(s => s.Date).ToList();
        var moneyOut = group[0].AmountCents < 0;
        if (group.Count < 2 || group.Exists(s => s.AmountCents < 0 != moneyOut)) return null;
        if (FrequencyOf(group) is not { } frequency) return null;

        var twiceMedian = TwiceMedian([.. group.Select(s => s.AmountCents)]);
        // Otherwise groceries would look like a weekly bill.
        if (moneyOut && !AllWithin(SteadyPercent)) return null;
        var varies = !AllWithin(FixedPercent);
        var last = group[^1];
        if (CommonText(group) is not { } text || new Schedule(frequency, last.Date).NextAfter(last.Date) is not { } nextDue) return null;
        return new(key, last.AccountId, text, frequency, varies ? twiceMedian / 2 : last.AmountCents, varies, nextDue, group, otherAccountId, all.Count(s => (s.Date, s.AmountCents) == (last.Date, last.AmountCents)));

        bool AllWithin(int percent) => group.TrueForAll(s => Math.Abs(2 * s.AmountCents - twiceMedian) * 100 <= Math.Abs(twiceMedian) * percent);
    }

    private static Frequency? FrequencyOf(List<Seen> group)
    {
        var gaps = group.Zip(group.Skip(1), (a, b) => (long)(b.Date.DayNumber - a.Date.DayNumber)).ToList();
        var twiceMedian = TwiceMedian(gaps);
        foreach (var (frequency, shortest, longest) in Ranges)
        {
            if (twiceMedian < 2 * shortest || twiceMedian > 2 * longest) continue;
            // A gap of 31 days or more is a month, never four weeks.
            if (frequency == Frequency.FourWeekly && gaps.Exists(g => g > longest)) continue;
            if (group.Count < 3 && frequency != Frequency.Yearly) return null;
            return gaps.Count(g => g >= shortest && g <= longest) * 4 >= gaps.Count * 3 ? frequency : null;
        }

        return null;
    }

    /// <summary>Twice the middle value, or the two middle values added together, so it stays whole.</summary>
    private static long TwiceMedian(List<long> values)
    {
        values.Sort();
        return values[(values.Count - 1) / 2] + values[values.Count / 2];
    }

    /// <summary>The longest run of whole words that every description contains; null when there is none.</summary>
    private static string? CommonText(List<Seen> group)
    {
        var texts = group.Select(s => s.MatchText).Distinct().ToList();
        if (texts.Count == 1) return texts[0];
        // Words on either side of a long number are never run together, so what is found really is in the text.
        var runs = LongNumbers().Split(texts[0]).Select(part => part.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return runs.SelectMany(words => Enumerable.Range(0, words.Length)
                .SelectMany(start => Enumerable.Range(1, words.Length - start).Select(count => string.Join(' ', words.Skip(start).Take(count)))))
            .Where(run => texts.TrueForAll(t => t.Contains(run, StringComparison.Ordinal)))
            .MaxBy(run => run.Length);
    }

    [GeneratedRegex("[0-9]{3,}")]
    private static partial Regex LongNumbers();
}
