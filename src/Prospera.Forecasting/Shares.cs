namespace Prospera.Forecasting;

/// <summary>One person's part of an account, in basis points. The order people were created in settles a tie.</summary>
public sealed record Owner(Guid PersonId, int BasisPoints, int CreatedOrder);

/// <summary>Divides an amount between owners so that the parts always add up to it, by the same rule as the accounts do.</summary>
public static class Shares
{
    /// <summary>
    /// Each owner's part, rounded toward zero to a cent. The cents left over go to the largest share, or to the person created
    /// first when shares tie.
    /// </summary>
    public static IReadOnlyDictionary<Guid, long> Split(long cents, IReadOnlyList<Owner> owners)
    {
        var parts = new Dictionary<Guid, long>(owners.Count);
        if (owners.Count == 0) return parts;

        var (left, first) = (cents, owners[0]);
        foreach (var owner in owners)
        {
            // 128 bits: the product of a large balance and 10000 can pass 64.
            var part = (long)((Int128)cents * owner.BasisPoints / 10_000);
            parts[owner.PersonId] = parts.GetValueOrDefault(owner.PersonId) + part;
            left -= part;
            if (Before(owner, first)) first = owner;
        }

        parts[first.PersonId] += left;
        return parts;
    }

    private static bool Before(Owner one, Owner other) =>
        (-one.BasisPoints, one.CreatedOrder, one.PersonId).CompareTo((-other.BasisPoints, other.CreatedOrder, other.PersonId)) < 0;
}
