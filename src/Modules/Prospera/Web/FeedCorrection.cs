using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Whether what an account opened with can be corrected by what it differs from its bank's balance.</summary>
internal enum FeedCorrectionState
{
    /// <summary>They agree, a fetch waits, or the last one wasn't all there was.</summary>
    None,
    /// <summary>Payments that couldn't be read aren't here, and their amounts would go into the opening.</summary>
    Unread,
    /// <summary>A finished reconciliation agrees, so the opening is right.</summary>
    Statement,
    /// <summary>A payment on its way settles by itself in some days.</summary>
    TooSoon,
    /// <summary>The amount changes, as it does with payments on their way.</summary>
    Moves,
    /// <summary>They have differed by the same amount for some days, as they do when the opening is out.</summary>
    Offered,
}

/// <summary>Taking the bank's balance for the account's, which the page offers and its form does by the same rule.</summary>
internal static class FeedCorrection
{
    /// <param name="values">What was recorded of the account here, its finished reconciliations included.</param>
    public static FeedCorrectionState Of(BankFeedAccount feed, IEnumerable<RecordedValue> values, DateOnly today) =>
        feed is not { OffSince: not null, CanTakeBalance: true, HasBankBalanceCents: true, HasHereCents: true } ? FeedCorrectionState.None
        : feed.HasUnread ? FeedCorrectionState.Unread
        : Agreeing(values) is not null ? FeedCorrectionState.Statement
        : FeedText.IsSteady(feed, today) ? FeedCorrectionState.Offered
        : feed.OffCount > feed.SameCount ? FeedCorrectionState.Moves : FeedCorrectionState.TooSoon;

    /// <summary>The day of the latest finished reconciliation that agrees now; null when none does.</summary>
    public static DateOnly? Agreeing(IEnumerable<RecordedValue> values) =>
        values.Where(v => v.Reconciled && v.HasCalculatedCents && v.CalculatedCents == v.AmountCents).Max(v => (DateOnly?)v.Date.ToDay());

    /// <summary>Corrects the opening as somebody was shown it. A post made by hand gets no further than the page would.</summary>
    /// <param name="version">The account's, as it was shown.</param>
    /// <param name="bank">The bank's balance that was shown.</param>
    /// <param name="here">Ours.</param>
    public static async Task TakeAsync(Guid id, uint version, long bank, long here, ProsperaApiClient api, HouseholdClock clock, CancellationToken ct)
    {
        var feed = (await api.GetBankFeedAccountAsync(id.ToString(), ct)).Account;
        if (!feed.HasBankBalanceCents || !feed.HasHereCents || (feed.BankBalanceCents, feed.HereCents) != (bank, here)) throw new ApiStaleException("The balances changed.");
        if (Of(feed, await api.ListValuesAsync(feed.AccountId, ct), clock.Today()) != FeedCorrectionState.Offered) throw new ApiPreconditionException("The bank’s balance can’t be used now. The account’s page at the bank says why.");
        await AccountForms.CorrectAsync(await api.GetAccountAsync(feed.AccountId, ct), version, bank - here, api, ct);
    }
}
