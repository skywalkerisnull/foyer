using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>What was ever entered in an account, which is what keeps it from being deleted.</summary>
internal static class AccountEntries
{
    /// <summary>"transactions", "holdings entered", "recorded values" or "statement balances"; null when nothing was.</summary>
    public static async Task<string?> WhatAsync(ProsperaApiClient api, Account account, CancellationToken ct)
    {
        if (account.Source == BalanceSource.Transactions && (await api.ListTransactionsAsync(new() { AccountId = account.Id, PageSize = 1 }, ct)).TotalCount > 0) return "transactions";
        if (account.Source == BalanceSource.Holdings && (await api.ListHoldingsAsync(ct: ct)).Holdings.Any(h => h.AccountId == account.Id)) return "holdings entered";
        return (await api.ListValuesAsync(account.Id, ct)).Count == 0 ? null : account.Source == BalanceSource.Transactions ? "statement balances" : "recorded values";
    }
}
