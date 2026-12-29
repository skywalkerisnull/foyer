using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Plain words about one side of a transfer.</summary>
internal static partial class TransferText
{
    /// <summary>Whether it waits for the other side: it names an account with transactions of its own, and none is linked.</summary>
    public static bool IsWaiting(Transaction row, HouseholdNames names) =>
        row.TransferAccountId.Length > 0 && row.TransferTransactionId.Length == 0 && names.Account(row.TransferAccountId) is { Source: BalanceSource.Transactions };

    /// <summary>"Linked by Prospera: pays Card payment, due 14 Dec"; null when a person did it.</summary>
    public static string? ByProspera(Transaction? row) => row is not { LinkedBy: TransferLinker.Prospera } ? null
        : (row.StraightThrough ? "Zeroed out by Prospera" : row.TransferTransactionId.Length > 0 ? "Linked by Prospera" : "Marked by Prospera") + (row.LinkedReason.Length > 0 ? $": {row.LinkedReason}" : "");

    /// <summary>What came into an account and left it again at once, as every list of transactions says it.</summary>
    public const string StraightThrough = "Passed straight through";

    /// <summary>"May be a transfer to Joint everyday", of one that fits what was zeroed out there; null for any other.</summary>
    public static string? MayBe(Transaction row, HouseholdNames names) =>
        row.MayBeTransferWithAccountId.Length == 0 ? null : $"May be a transfer {(row.AmountCents < 0 ? "to" : "from")} {names.AccountName(row.MayBeTransferWithAccountId)}";

    /// <summary>What confirming a suggestion undoes, when one of the two was zeroed out as gone straight through; null for any other.</summary>
    public static string? Undoes(TransferSuggestion pair, HouseholdNames names)
    {
        if ((pair.Incoming.StraightThrough ? pair.Incoming : pair.Outgoing.StraightThrough ? pair.Outgoing : null) is not { } passed) return null;
        var on = names.AccountName(passed.AccountId);
        return pair.Onward is not null ? $"It didn't only pass through {on}: both ends are here, so these are two transfers."
            : passed.AmountCents > 0 ? $"This passed straight through {on} and was zeroed out. Confirming undoes that, and what went out of {on} counts as spending again."
            : $"This passed straight through {on} and was zeroed out. Confirming undoes that, and what came into {on} counts as money in again.";
    }

    /// <summary>"Transfer to Savings", or that it passed straight through.</summary>
    public static string Where(long cents, string accountId, string otherAccountId, HouseholdNames names) =>
        accountId == otherAccountId ? StraightThrough : $"Transfer {(cents < 0 ? "to" : "from")} {names.AccountName(otherAccountId)}";

    /// <summary>"28 payments came in and went straight out again", as every page that asks about them says it.</summary>
    public static string WentStraightOut(int count) => count == 1 ? "1 payment came in and went straight out again" : FormattableString.Invariant($"{count:N0} payments came in and went straight out again");

    /// <summary>What the bank wrote, cut where a word follows another without a space: "EXAMPLE" and "Lifeline".</summary>
    public static string[] Parts(string text) => RunTogether().Split(text);

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=\p{Lu})(?=\p{Lu}\p{Ll})|(?<=\p{Ll})(?=\p{Lu})")]
    private static partial System.Text.RegularExpressions.Regex RunTogether();

    /// <summary>Why a pair is asked about, in a few words beside it.</summary>
    public static string Why(StraightThroughPair pair)
    {
        var days = pair.Outgoing.Date.ToDay().DayNumber - pair.Incoming.Date.ToDay().DayNumber;
        var apart = days switch { 0 => "the same day", 1 => "the next day", > 0 => $"{days} days later", _ => $"{SpanText.Days(-days)} before" };
        return pair.Doubt switch
        {
            StraightThroughDoubt.None when pair.Reason.Length > 0 => char.ToUpperInvariant(pair.Reason[0]) + pair.Reason[1..],
            StraightThroughDoubt.DayBefore => "It left the day before",
            StraightThroughDoubt.Repeats => "The same amount comes or goes on other days too",
            StraightThroughDoubt.Pay => "It may be pay, or something that comes regularly",
            StraightThroughDoubt.Days => $"It left {apart}",
            StraightThroughDoubt.HowItLeft => "The bank doesn't say it was sent on",
            StraightThroughDoubt.Several => "Another one fits too",
            StraightThroughDoubt.Undone => "One of you undid it before",
            _ => $"The same amount, {apart}",
        };
    }

    /// <summary>Over those whose sender the bank's words don't show, and over those that somebody undid.</summary>
    public const string NoSender = "No name given", UndoneBefore = "You undid these before";

    /// <summary>"Zero out 19 pairs, $2,340.00": what the button does with what is ticked. js/app.js says the same as the ticks change.</summary>
    public static string ZeroOut(IReadOnlyCollection<StraightThroughPair> ticked) =>
        ticked.Count == 0 ? ZeroOutTicked : $"Zero out {Ticked(ticked)}";

    public const string ZeroOutTicked = "Zero out the ticked ones";

    /// <summary>What that changes: "Income and spending since 3 Mar 2026 go down by that much."</summary>
    public static string ZeroOutChanges(IReadOnlyCollection<StraightThroughPair> ticked) =>
        ticked.Count == 0 ? NothingTicked : $"Income and spending since {DayText.Short(ticked.Min(From))} go down by that much.";

    public const string NothingTicked = "Nothing is ticked.";

    /// <summary>The same where nothing on the page follows the ticks, so it is said of those ticked at first.</summary>
    public static string ZeroOutAtFirst(IReadOnlyCollection<StraightThroughPair> ticked) =>
        ticked.Count == 0 ? "Nothing is ticked at first." : $"Ticked at first: {Ticked(ticked)}. {ZeroOutChanges(ticked)}";

    private static string Ticked(IReadOnlyCollection<StraightThroughPair> ticked) => $"{(ticked.Count == 1 ? "1 pair" : FormattableString.Invariant($"{ticked.Count:N0} pairs"))}, {MoneyText.Format(ticked.Sum(p => p.Incoming.AmountCents))}";

    /// <summary>The first day whose figures zeroing it out changes.</summary>
    public static DateOnly From(StraightThroughPair pair) => pair.Incoming.Date.ToDay() is var came && pair.Outgoing.Date.ToDay() is var left && left < came ? left : came;

    /// <summary>Money sent to or from an account whose own records don't have it, as every page says it.</summary>
    public const string NotInRecords = "not in its records yet";

    /// <summary>What undoing does to the transactions, before it is done.</summary>
    /// <param name="both">Whether the other side is here too.</param>
    public static string Undoing(bool both) => (both ? "Both transactions stay." : "The transaction stays.") + " If linking took a category off and Prospera kept it, it comes back.";

    /// <summary>"$500.00 from Joint everyday on 5 January counts as a transfer to Sam's card, and Sam's card doesn't show it".</summary>
    public static string Missing(MissingSide side) =>
        $"{MoneyText.Format(Math.Abs(side.AmountCents))} {(side.AmountCents < 0 ? "from" : "into")} {side.AccountName} on {DayText.Short(side.Date.ToDay())} counts as a transfer {(side.AmountCents < 0 ? "to" : "from")} {side.OtherAccountName}, and {side.OtherAccountName} doesn't show it";

    /// <summary>"Joint everyday to Sam's card", and what was kept on the way.</summary>
    public static string Joined(JoinedPayment payment, HouseholdNames names) =>
        $"{names.AccountName(payment.Left[0].AccountId)} to {AccountText.List([.. payment.Arrived.Select(a => names.AccountName(a.AccountId)).Distinct()])}{(payment.FeeCents > 0 ? $", {MoneyText.Format(payment.FeeCents)} of it a fee" : "")}";

    /// <summary>What of it hasn't arrived anywhere; null when nothing.</summary>
    public static string? StillMissing(JoinedPayment payment) => payment.MissingCents == 0 ? null
        : $"{MoneyText.Format(payment.MissingCents)} of it isn't marked as reaching any account yet. Mark it where it arrived.";

    /// <summary>"$1,500.00 reached Sam's card on 2 December".</summary>
    public static string Side(JoinedSide side, HouseholdNames names) =>
        $"{MoneyText.Format(Math.Abs(side.AmountCents))} {(side.AmountCents < 0 ? "left" : "reached")} {names.AccountName(side.AccountId)} on {DayText.Short(side.Date.ToDay())}";

    /// <summary>"3 transfers aren't in the other account's records", for one line.</summary>
    public static string Missing(int count) => count == 1 ? "1 transfer isn't in the other account's records" : $"{count} transfers aren't in the other accounts' records";

    /// <summary>"3 movements look like transfers between your accounts and aren't linked", as every page that warns of it says it.</summary>
    public static string Unlinked(int count) => count == 1
        ? "1 movement looks like a transfer between your accounts and isn't linked"
        : $"{count} movements look like transfers between your accounts and aren't linked";
}
