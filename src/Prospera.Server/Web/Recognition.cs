using Prospera.Contracts.V1;
using Prospera.Server.Recurring;
using Prospera.Server.Transactions;

namespace Prospera.Server.Web;

/// <summary>What a recurring item's transactions are recognised by, and what else in the account has that text.</summary>
/// <param name="Text">The text, as it is compared.</param>
/// <param name="Varies">Whether any amount will do.</param>
/// <param name="AccountId">The account whose transactions are looked at.</param>
/// <param name="Other">The latest description that has the text and seems to be of something else; null when none does.</param>
public sealed record Recognition(string Text, bool Varies, string AccountId, string? Other)
{
    /// <summary>The most pages of transactions to look at.</summary>
    private const int MostPages = 4;

    /// <summary>Whether the text is only words that banks put on many payments.</summary>
    public bool IsOnlyBankWords => !RecurringDetector.SaysWho(Text);

    public bool IsDoubtful => IsOnlyBankWords || Other is not null;

    /// <summary>Null when there is no text or account to look for.</summary>
    /// <param name="known">The ids of transactions that are the item's. Without any, the description most of them have is taken to be it.</param>
    public static async Task<Recognition?> LoadAsync(ProsperaApiClient api, string accountId, string typed, bool varies, bool moneyOut, IReadOnlyCollection<string> known, CancellationToken ct)
    {
        var text = MatchText.From(typed);
        if (text.Length == 0 || !Guid.TryParse(accountId, out _)) return null;
        var request = new ListTransactionsRequest { AccountId = accountId, RuleText = text };
        var found = new List<Transaction>();
        for (var page = 0; page < MostPages; page++)
        {
            var answer = await api.ListTransactionsAsync(request, ct);
            found.AddRange(answer.Transactions.Where(t => t.AmountCents < 0 == moneyOut));
            if (answer.NextPageToken.Length == 0) break;
            request.PageToken = answer.NextPageToken;
        }

        var kinds = found.GroupBy(t => RecurringDetector.KeyOf(MatchText.From(t.Description))).ToList();
        var own = kinds.Where(k => k.Any(t => known.Contains(t.Id))).ToList();
        if (own.Count == 0) own = [.. kinds.OrderByDescending(k => k.Count()).Take(1)];
        return new(text, varies, accountId, kinds.Except(own).SelectMany(k => k).MaxBy(t => t.Date.ToDay())?.Description);
    }
}
