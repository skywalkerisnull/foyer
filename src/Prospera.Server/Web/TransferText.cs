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

    /// <summary>"3 movements look like transfers between your accounts and aren't linked", as every page that warns of it says it.</summary>
    public static string Unlinked(int count) => count == 1
        ? "1 movement looks like a transfer between your accounts and isn't linked"
        : $"{count} movements look like transfers between your accounts and aren't linked";
}
