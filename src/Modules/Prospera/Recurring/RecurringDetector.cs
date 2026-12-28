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

/// <summary>How alike amounts must be to be the same thing's, as the home chose.</summary>
/// <param name="SamePercent">Within this of each other they are one amount, as they are where a payment is matched with an item: <see cref="PaymentMatch.AmountPercent"/>.</param>
/// <param name="SteadyPercent">Within this money out is a bill whose amount varies. Never less than the other: their bounds see to it.</param>
public sealed record AmountsAlike(int SamePercent, int SteadyPercent)
{
    public static AmountsAlike Of(Infrastructure.HomeChoices home) => new(home.Get(ProsperaSettings.MatchAmount), home.Get(ProsperaSettings.FoundAmount));
}

/// <summary>Finds likely recurring items by how steadily similar transactions come, and how alike their amounts are.</summary>
public static partial class RecurringDetector
{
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

    /// <summary>
    /// What banks put on many payments: how the money moved, not who it went to. "ACME DIRECT DEBIT" has a word more than these.
    /// </summary>
    private static readonly HashSet<string> BankWords =
    [
        "A/C", "ACCOUNT", "AND", "ATM", "AUTOMATIC", "BANKING", "BPAY", "BY", "CARD", "CREDIT", "DATE", "DEBIT", "DEPOSIT", "DIRECT", "EFT", "EFTPOS", "FAST", "FOR", "FROM",
        "FUNDS", "INTERNET", "MASTERCARD", "MOBILE", "NETBANK", "NO", "NPP", "NUMBER", "OF", "ONLINE", "ORDER", "OSKO", "PAY", "PAYID", "PAYMENT", "PAYMENTS", "PERIODICAL", "POS",
        "PURCHASE", "RECEIPT", "RECURRING", "REF", "REFERENCE", "SCHEDULED", "STANDING", "THE", "TO", "TRANSACTION", "TRANSFER", "VALUE", "VIA", "VISA", "WITHDRAWAL",
    ];

    /// <summary>What is likely among transactions that aren't transfers.</summary>
    /// <param name="account">Everything in their accounts, transfers too, that a suggestion must be told apart from.</param>
    public static IReadOnlyList<Suggestion> Suggest(IReadOnlyList<Seen> history, AmountsAlike alike, IReadOnlyList<Seen>? account = null)
    {
        var beside = Beside(account ?? history);
        return [.. history.GroupBy(s => (s.AccountId, Key: KeyOf(s.MatchText))).Where(g => g.Key.Key.Length > 0)
            .Select(g => Look([.. g], g.Key.Key, null, alike, seen => [.. beside[seen].Where(o => o.Key != g.Key.Key).Select(o => o.Seen)])).OfType<Suggestion>()];
    }

    /// <summary>
    /// What is likely among confirmed transfers, each seen from one of its accounts, whatever their descriptions. Where all those
    /// between two accounts aren't steady, extra ones may hide a steady one, so they are looked at by description.
    /// </summary>
    /// <param name="account">As for <see cref="Suggest"/>.</param>
    public static IReadOnlyList<Suggestion> SuggestTransfers(IReadOnlyList<(Guid OtherAccountId, Seen Seen)> history, AmountsAlike alike, IReadOnlyList<Seen>? account = null)
    {
        var beside = Beside(account ?? [.. history.Select(t => t.Seen)]);
        return [.. history.GroupBy(t => (t.Seen.AccountId, t.OtherAccountId))
            .SelectMany(g =>
            {
                var (key, other) = ($"TRANSFER {g.Key.OtherAccountId}", g.Key.OtherAccountId);
                return LookAt(g, key, other) is { } steady
                    ? [steady]
                    : g.GroupBy(t => KeyOf(t.Seen.MatchText)).Where(d => d.Key.Length > 0).Select(d => LookAt(d, $"{key} {d.Key}", other)).OfType<Suggestion>();
            })];

        Suggestion? LookAt(IEnumerable<(Guid OtherAccountId, Seen Seen)> group, string key, Guid other)
        {
            var all = group.Select(t => t.Seen).ToList();
            var mine = all.ToHashSet();
            return Look(all, key, other, alike, seen => [.. beside[seen].Select(o => o.Seen).Where(o => !mine.Contains(o))]);
        }
    }

    /// <summary>Whether a text says more than how the money moved, so that it can tell one payment from another.</summary>
    public static bool SaysWho(string matchText) =>
        matchText.Split(' ').Any(word => !BankWords.Contains(word) && (word.Count(char.IsLetter) > 1 || LongNumbers().IsMatch(word)));

    /// <summary>Transactions by account and which way the money went: those the other way are never taken for one another.</summary>
    private static ILookup<(Guid AccountId, bool MoneyOut), (string Key, Seen Seen)> Beside(IReadOnlyList<Seen> account) =>
        account.ToLookup(s => (s.AccountId, s.AmountCents < 0), s => (KeyOf(s.MatchText), s));

    /// <summary>A description without what changes from one to the next: numbers of three digits or more.</summary>
    public static string KeyOf(string matchText) => Transactions.MatchText.From(LongNumbers().Replace(matchText, ""));

    /// <param name="besides">Gives the account's other transactions that go the same way.</param>
    private static Suggestion? Look(List<Seen> all, string key, Guid? otherAccountId, AmountsAlike alike, Func<(Guid AccountId, bool MoneyOut), List<Seen>> besides)
    {
        // Two phone plans at one price are charged as two of the same on one day. Each is an item of its own.
        var group = all.DistinctBy(s => (s.Date, s.AmountCents)).OrderBy(s => s.Date).ToList();
        var moneyOut = group[0].AmountCents < 0;
        if (group.Count < 2 || group.Exists(s => s.AmountCents < 0 != moneyOut)) return null;
        if (FrequencyOf(group) is not { } frequency) return null;

        var twiceMedian = TwiceMedian([.. group.Select(s => s.AmountCents)]);
        // Otherwise groceries would look like a weekly bill.
        if (moneyOut && !AllWithin(alike.SteadyPercent)) return null;
        var varies = !AllWithin(alike.SamePercent);
        var last = group[^1];
        if (new Schedule(frequency, last.Date).NextAfter(last.Date) is not { } nextDue) return null;
        var others = besides((last.AccountId, moneyOut));
        if (TextOf(group, others) is not var (text, isOwn)) return null;
        // Without a text of its own, only its amount tells it apart: not when that varies, or when another has much the same.
        if (!isOwn && (varies || others.Exists(IsTakenForIt))) return null;
        return new(key, last.AccountId, text, frequency, varies ? twiceMedian / 2 : last.AmountCents, varies, nextDue, group, otherAccountId, all.Count(s => (s.Date, s.AmountCents) == (last.Date, last.AmountCents)));

        bool AllWithin(int percent) => group.TrueForAll(s => Math.Abs(2 * s.AmountCents - twiceMedian) * 100 <= Math.Abs(twiceMedian) * percent);

        // The same amount on the same day is one more just like it, which is an item of its own.
        bool IsTakenForIt(Seen other) => other.MatchText.Contains(text, StringComparison.Ordinal)
            && Math.Abs(other.AmountCents - last.AmountCents) * 100 <= Math.Abs(last.AmountCents) * alike.SamePercent
            && !group.Exists(s => (s.Date, s.AmountCents) == (other.Date, other.AmountCents));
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

    /// <summary>
    /// The longest text of whole words that every description contains and no other transaction does, and that says who it is.
    /// Failing that, the longest they all contain, which isn't its own. Null when they have none.
    /// </summary>
    private static (string Text, bool IsOwn)? TextOf(List<Seen> group, List<Seen> others)
    {
        var texts = group.Select(s => s.MatchText).Distinct().ToList();
        // Words on either side of a long number are never run together, so what is found really is in the text.
        var runs = LongNumbers().Split(texts[0]).Select(part => part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .SelectMany(words => Enumerable.Range(0, words.Length)
                .SelectMany(start => Enumerable.Range(1, words.Length - start).Select(count => string.Join(' ', words.Skip(start).Take(count)))));
        var shared = runs.Prepend(texts[0]).Where(run => texts.TrueForAll(t => t.Contains(run, StringComparison.Ordinal))).Distinct().OrderByDescending(run => run.Length).ToList();
        if (shared.Count == 0) return null;
        var otherTexts = others.Select(o => o.MatchText).Distinct().ToList();
        return shared.Find(run => SaysWho(run) && !otherTexts.Exists(t => t.Contains(run, StringComparison.Ordinal))) is { } own ? (own, true) : (shared[0], false);
    }

    [GeneratedRegex("[0-9]{3,}")]
    private static partial Regex LongNumbers();
}
