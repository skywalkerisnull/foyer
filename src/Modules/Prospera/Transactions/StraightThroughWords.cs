using System.Text.RegularExpressions;

namespace Prospera.Server.Transactions;

/// <summary>How money left an account, by the bank's words alone.</summary>
internal enum Leaving
{
    /// <summary>They say neither.</summary>
    Unclear,
    /// <summary>Somebody sent it: a transfer or a payment from the bank's own app.</summary>
    Sent,
    /// <summary>A card paid a shop.</summary>
    Bought,
}

/// <summary>
/// What the descriptions of money that came in and went out again say. Some banks put the sender's name in capitals straight before what the sender wrote:
/// "ALEXANDRA M EXAMPLELifeline". The name says who it is from, and the rest is what the other description can say too.
/// </summary>
internal sealed partial class StraightThroughWords
{
    /// <summary>How many letters in a row both must have. Fewer are in too many descriptions by chance.</summary>
    public const int SharedLetters = 6;

    /// <summary>What banks write by themselves, and what people write of any payment.</summary>
    private static readonly HashSet<string> SaysNothing =
    [
        "ONLINE", "INTERNET", "MOBILE", "BANK", "BANKING", "TRANSFER", "TRANSFERS", "TFR", "XFER", "PAYMENT", "PAYMENTS", "PAID", "PAY", "PAYID", "PAYANYONE", "OSKO", "NPP", "FAST",
        "DIRECT", "CREDIT", "DEBIT", "DEPOSIT", "WITHDRAWAL", "RECEIVED", "INWARD", "OUTWARD", "REFERENCE", "REF", "FROM", "TO", "FOR", "THE", "AND", "ACCOUNT", "ACC", "MR", "MRS", "MS", "DR",
    ];

    /// <summary>What says when, or for which pot of money, and not what for: two payments that are nothing to do with each other can both say it.</summary>
    private static readonly HashSet<string> SaysLittle =
    [
        "JANUARY", "FEBRUARY", "MARCH", "APRIL", "MAY", "JUNE", "JULY", "AUGUST", "SEPTEMBER", "OCTOBER", "NOVEMBER", "DECEMBER", "JAN", "FEB", "MAR", "APR", "JUN", "JUL", "AUG", "SEP", "SEPT", "OCT", "NOV", "DEC",
        "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY", "SUNDAY", "TODAY", "YESTERDAY", "TOMORROW", "DAILY", "WEEK", "WEEKS", "WEEKLY", "WEEKEND", "FORTNIGHT", "FORTNIGHTLY", "MONTH", "MONTHS",
        "MONTHLY", "QUARTER", "QUARTERLY", "YEAR", "YEARLY", "ANNUAL", "TERM", "SUMMER", "AUTUMN", "WINTER", "SPRING",
        "INVOICE", "INVOICES", "BILL", "BILLS", "RECEIPT", "ORDER", "NUMBER", "CUSTOMER", "CLIENT", "STATEMENT", "BALANCE", "AMOUNT", "MONEY", "CASH", "FUND", "FUNDS", "BUDGET", "ALLOWANCE", "SHARE", "HALF", "SPLIT",
        "CONTRIBUTION", "CONTRIBUTIONS", "CONTRIB", "SAVING", "SAVINGS", "SAVER", "HOLIDAY", "HOLIDAYS", "VACATION", "TRAVEL", "GROCERY", "GROCERIES", "SHOPPING", "FOOD", "HOUSE", "HOUSEHOLD", "HOUSEKEEPING", "HOME",
        "FAMILY", "JOINT", "EVERYDAY", "SPENDING", "EXPENSE", "EXPENSES", "RENT", "MORTGAGE", "LOAN", "REPAYMENT", "REPAYMENTS", "REIMBURSE", "REIMBURSEMENT", "SCHOOL", "KIDS", "CHILDREN", "PRESENT", "PRESENTS", "GIFT",
        "GIFTS", "BIRTHDAY", "CHRISTMAS", "EASTER", "THANKS", "THANK", "YOU", "THANKYOU", "PLEASE", "EXTRA", "EMERGENCY", "REGULAR", "SCHEDULED", "RECURRING", "AUTOMATIC",
    ];

    /// <summary>Everyone whose name could be told from what they wrote, the longest first.</summary>
    private readonly string[] senders;

    /// <param name="arrived">The descriptions of what came in, as the bank wrote them. A name that one of them shows is known in the others, however they go on.</param>
    public StraightThroughWords(IEnumerable<string> arrived) =>
        senders = [.. arrived.Select(Glued).OfType<string>().Distinct().OrderByDescending(s => s.Length).ThenBy(s => s, StringComparer.Ordinal)];

    /// <summary>Who money came from, in capitals; null when the description doesn't show where the name ends.</summary>
    public string? SenderOf(string description)
    {
        var text = WithoutBank(description);
        return senders.FirstOrDefault(s => text.StartsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What both descriptions say, other than the sender's name and what banks write; null when that is less than <see cref="SharedLetters"/> letters in a row, or the sender isn't known.</summary>
    public string? Shared(string arrived, string left)
    {
        // Without knowing where the name ends, the name itself would look like something they share.
        if (SenderOf(arrived) is not { } sender) return null;
        var name = Words().Matches(sender).Select(m => m.Value).ToHashSet();
        var (one, other) = (Telling(WithoutBank(arrived)[sender.Length..], name), Telling(left, name));
        var best = "";
        var before = new int[other.Length + 1];
        foreach (var letter in one.Select((c, i) => (c, i)))
        {
            var now = new int[other.Length + 1];
            for (var j = 0; j < other.Length; j++)
            {
                if (letter.c == Gap || letter.c != other[j]) continue;
                now[j + 1] = before[j] + 1;
                if (now[j + 1] > best.Length) best = one.Substring(letter.i + 1 - now[j + 1], now[j + 1]);
            }

            before = now;
        }

        // The words can be run together, or one of them be cut: what is left has to say something.
        var telling = SaysLittle.Where(w => w.Length >= 4).OrderByDescending(w => w.Length).ThenBy(w => w, StringComparer.Ordinal).Aggregate(best, (left, w) => left.Replace(w, "", StringComparison.Ordinal));
        return telling.Length >= SharedLetters && !SaysLittle.Any(w => w.Contains(telling, StringComparison.Ordinal)) ? best : null;
    }

    /// <summary>
    /// Whether both say what for. One that says nothing, or only when or which pot of money ("February contribution", "Savings"), may be a home's money being shared out.
    /// </summary>
    public bool SayWhatFor(string arrived, string left)
    {
        var name = SenderOf(arrived) is { } sender ? Words().Matches(sender).Select(m => m.Value).ToHashSet() : [];
        return new[] { arrived, left }.All(text => Said(text) is { Count: > 0 } said && !said.Exists(SaysLittle.Contains));

        List<string> Said(string text) => [.. Words().Matches(RunTogether().Replace(WithoutName(text), " ").ToUpperInvariant()).Select(m => m.Value).Where(w => w.Length > 1 && !SaysNothing.Contains(w) && !name.Contains(w))];

        // The bank runs the name and the words together, and both can be in capitals.
        string WithoutName(string text) => SenderOf(text) is { } known && WithoutBank(text) is var plain && plain.StartsWith(known, StringComparison.OrdinalIgnoreCase) ? plain[known.Length..] : text;
    }

    /// <summary>Whether somebody sent it or a card bought something.</summary>
    public static Leaving Of(string description)
    {
        var text = MatchText.From(description);
        // A shop can have "online" in its name, and a card's row can say "payment".
        return ByCard().IsMatch(text) ? Leaving.Bought : ByTransfer().IsMatch(text) ? Leaving.Sent : Leaving.Unclear;
    }

    /// <summary>Whether it says that it is money given back.</summary>
    public static bool SaysRefund(string description) => GivenBack().IsMatch(MatchText.From(description));

    /// <summary>Whether it says that it is pay, a pension, or from a company.</summary>
    public static bool SaysPay(string description) => ByEmployer().IsMatch(MatchText.From(description));

    private const char Gap = '|';

    /// <summary>The letters in capitals without spaces, with a gap for each word that says nothing.</summary>
    private static string Telling(string text, HashSet<string> name) =>
        string.Concat(NotSaid().Replace(RunTogether().Replace(text, " ").ToUpperInvariant(), $" {Gap} ").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => SaysNothing.Contains(w) || SaysLittle.Contains(w) || name.Contains(w) ? $"{Gap}" : w));

    /// <summary>The name before the first small letter's word; null when there is none, or it is a single word, which can be anything.</summary>
    private static string? Glued(string description) =>
        Name().Match(WithoutBank(description)) is { Success: true } found && found.Value.Contains(' ', StringComparison.Ordinal) ? found.Value : null;

    /// <summary>The description with single spaces, from its first word that isn't the bank's.</summary>
    private static string WithoutBank(string description)
    {
        var words = description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.SkipWhile(w => SaysNothing.Contains(w.ToUpperInvariant())));
    }

    [GeneratedRegex(@"^[A-Z][A-Z'. -]*[A-Z](?=\s*[A-Z][a-z])")]
    private static partial Regex Name();

    /// <summary>Where a word begins inside another: "KidsSwimming".</summary>
    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")]
    private static partial Regex RunTogether();

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Words();

    [GeneratedRegex(@"[^\p{L}\s]+")]
    private static partial Regex NotSaid();

    // "ONLINE D7217 ...": the bank's word and its reference. Not "ANY SHOP ONLINE".
    [GeneratedRegex(@"^(?:ONLINE|INTERNET|MOBILE) (?:[A-Z]{0,2}[0-9]{3,}|BANKING|TRANSFER|PAYMENT)\b|\b(?:TRANSFER|TFR|XFER|OSKO|PAYID|PAYANYONE|PAY ANYONE|NPP|FAST PAYMENT)\b")]
    private static partial Regex ByTransfer();

    [GeneratedRegex(@"\b(?:VISA|MASTERCARD|EFTPOS|POS|PURCHASE|CARD|AUTHORISATION|TAP AND PAY)\b")]
    private static partial Regex ByCard();

    // Not "PAY ANYONE", the bank's word for sending.
    [GeneratedRegex(@"\b(?:SALARY|SALARIES|WAGE|WAGES|PAYROLL|PAYSLIP|PAY(?! ANYONE)|PTY|LTD|PENSION|CENTRELINK|DIVIDEND)\b")]
    private static partial Regex ByEmployer();

    [GeneratedRegex(@"\b(?:REFUND|REFUNDED|REVERSAL|REVERSED|CHARGEBACK|RETURN|RETURNED|DISHONOUR|DISHONOURED)\b")]
    private static partial Regex GivenBack();
}
