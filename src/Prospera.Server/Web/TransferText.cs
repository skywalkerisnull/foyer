using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Plain words about one side of a transfer.</summary>
internal static class TransferText
{
    /// <summary>Whether it waits for the other side: it names an account with transactions of its own, and none is linked.</summary>
    public static bool IsWaiting(Transaction row, HouseholdNames names) =>
        row.TransferAccountId.Length > 0 && row.TransferTransactionId.Length == 0 && names.Account(row.TransferAccountId) is { Source: BalanceSource.Transactions };

    /// <summary>"Linked by Prospera: pays Card payment, due 14 Dec"; null when a person did it.</summary>
    public static string? ByProspera(Transaction? row) => row is not { LinkedBy: TransferLinker.Prospera } ? null
        : (row.TransferTransactionId.Length > 0 ? "Linked by Prospera" : "Marked by Prospera") + (row.LinkedReason.Length > 0 ? $": {row.LinkedReason}" : "");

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
