using Prospera.Forecasting.Checks;
using Prospera.Server.Data;
using Prospera.Server.Loans;

namespace Prospera.Server.Savings;

/// <summary>
/// The only place that says which balances are a bank's own, and not one that somebody typed or that was worked out here. What an account has paid is only told
/// where one of them agrees with the account.
/// </summary>
internal static class BankBalances
{
    /// <summary>
    /// The balances of finished statements. A bank file's isn't among them: an import keeps neither the balance its file gave nor whether the account agreed with it, and an
    /// opening worked back from a file looks the same as one somebody typed. Whatever keeps a bank's balance later, a file's or a bank feed's, is added here.
    /// </summary>
    public static IReadOnlyList<Entry> Of(AccountEntity account, AccountLedgers ledgers) => [.. ledgers.FinishedOf(account.Id)];
}
