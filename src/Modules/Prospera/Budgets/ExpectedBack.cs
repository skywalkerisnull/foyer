namespace Prospera.Server.Budgets;

/// <summary>What an envelope had bought on one budget's accounts in a week, less refunds: another's, or its own.</summary>
public sealed record BoughtByOther(Guid EnvelopeId, Guid Other, int Week, long Cents);

/// <summary>What a budget's envelopes will put on someone's accounts in the days to come, going by some full weeks.</summary>
public static class ExpectedBack
{
    /// <summary>
    /// The least of those weeks, for as many days. Of each envelope it is no more than the envelope is taken to spend in those days, because only that was
    /// taken off already. When it is bought from on several budgets' accounts, its own too, each has a share of its amount by what was bought there.
    /// </summary>
    /// <param name="own">What each envelope is taken to spend in those days.</param>
    public static long Least(IReadOnlyCollection<BoughtByOther> bought, Guid other, int weeks, int days, Func<Guid, long> own)
    {
        return Enumerable.Range(0, weeks).Select(week => Math.Max(0, bought.Where(b => b.Week == week).GroupBy(b => b.EnvelopeId).Sum(Of))).DefaultIfEmpty().Min();

        long Of(IGrouping<Guid, BoughtByOther> envelope)
        {
            var (theirs, all, most) = (envelope.Where(b => b.Other == other).Sum(b => b.Cents), envelope.Sum(b => Math.Max(0, b.Cents)), Math.Max(0, own(envelope.Key)));
            return theirs <= 0 || all * days / 7 <= most ? theirs * days / 7 : (long)((Int128)most * theirs / all);
        }
    }
}
