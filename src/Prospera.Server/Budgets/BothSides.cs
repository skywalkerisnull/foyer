namespace Prospera.Server.Budgets;

/// <summary>A transaction of a transfer between two budgets.</summary>
/// <param name="Cents">How much of it belongs to the transfer; never negative.</param>
public sealed record CrossingSide(Guid Id, DateOnly On, long Cents, Guid AccountId = default);

/// <summary>
/// Puts together what was marked as a transfer on both accounts, so that one payment isn't taken for two. A payment can arrive in several parts, and
/// a little less can arrive than left.
/// </summary>
public static class BothSides
{
    /// <summary>How many days apart the two sides may be.</summary>
    public const int Days = 10;

    /// <summary>What didn't arrive is a fee when it is at most this part of what left. More than that is still to arrive.</summary>
    private const int FeePart = 33;

    /// <param name="outs">What was marked where it left, from accounts of one budget to one account or the other way round: always the same two accounts.</param>
    /// <param name="ins">What was marked where it arrived, between the same two.</param>
    public static IReadOnlyList<Crossing> Join(Guid from, Guid to, IEnumerable<CrossingSide> outs, IEnumerable<CrossingSide> ins)
    {
        var (left, arrived) = (outs.OrderBy(o => o.On).ThenBy(o => o.Id).ToArray(), ins.OrderBy(i => i.On).ThenBy(i => i.Id).ToArray());
        var (leftOver, arrivedOver) = (left.Select(o => o.Cents).ToArray(), arrived.Select(i => i.Cents).ToArray());
        var parts = left.Select(_ => new List<CrossingSide>()).ToArray();

        // Equal amounts first, the nearest dates before others.
        foreach (var (o, i) in Pairs().Where(p => left[p.Out].Cents == arrived[p.In].Cents).OrderBy(p => Apart(p.Out, p.In)).ThenBy(p => p.Out).ThenBy(p => p.In).ToList())
        {
            if (leftOver[o] == left[o].Cents && arrivedOver[i] == arrived[i].Cents) Take(o, i);
        }

        // The rest in the order they happened.
        foreach (var (o, i) in Pairs().ToList()) Take(o, i);

        var crossings = new List<Crossing>();
        for (var o = 0; o < left.Length; o++)
        {
            var fee = parts[o].Count > 0 && leftOver[o] * FeePart <= left[o].Cents ? leftOver[o] : 0;
            var date = parts[o].Select(p => p.On).Append(left[o].On).Min();
            crossings.Add(new(left[o].Id, date, from, to, left[o].Cents - fee) { Out = [left[o] with { Cents = left[o].Cents - fee }], In = parts[o], FeeCents = fee });
        }

        for (var i = 0; i < arrived.Length; i++)
        {
            if (arrivedOver[i] > 0) crossings.Add(new(arrived[i].Id, arrived[i].On, from, to, arrivedOver[i]) { Out = [], In = [arrived[i] with { Cents = arrivedOver[i] }] });
        }

        return crossings;

        IEnumerable<(int Out, int In)> Pairs() => Enumerable.Range(0, left.Length).SelectMany(o => Enumerable.Range(0, arrived.Length).Where(i => Apart(o, i) <= Days).Select(i => (o, i)));
        int Apart(int o, int i) => Math.Abs(left[o].On.DayNumber - arrived[i].On.DayNumber);
        void Take(int o, int i)
        {
            var cents = Math.Min(leftOver[o], arrivedOver[i]);
            if (cents == 0) return;
            (leftOver[o], arrivedOver[i]) = (leftOver[o] - cents, arrivedOver[i] - cents);
            parts[o].Add(arrived[i] with { Cents = cents });
        }
    }
}
