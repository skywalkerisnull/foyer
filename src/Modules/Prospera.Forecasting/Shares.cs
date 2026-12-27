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
            var part = Part(cents, owner);
            parts[owner.PersonId] = parts.GetValueOrDefault(owner.PersonId) + part;
            left -= part;
            if (Before(owner, first)) first = owner;
        }

        parts[first.PersonId] += left;
        return parts;
    }

    /// <summary>One person's part: the same as <see cref="Split"/> gives them, without making anything, for runs of many events. No owner is there twice.</summary>
    public static long PartOf(Guid person, long cents, IReadOnlyList<Owner> owners)
    {
        var (own, left, first) = (0L, cents, 0);
        for (var i = 0; i < owners.Count; i++)
        {
            var part = Part(cents, owners[i]);
            if (owners[i].PersonId == person) own = part;
            left -= part;
            if (Before(owners[i], owners[first])) first = i;
        }

        return owners.Count > 0 && owners[first].PersonId == person ? own + left : own;
    }

    /// <summary>
    /// How far each owner's part moves when an amount becomes another, in the owners' order: the same as splitting both, without
    /// making anything, for runs of many events. No owner is there twice.
    /// </summary>
    internal static void Moved(long was, long now, IReadOnlyList<Owner> owners, Span<long> moved)
    {
        var (left, first) = (now - was, 0);
        for (var i = 0; i < owners.Count; i++)
        {
            moved[i] = Part(now, owners[i]) - Part(was, owners[i]);
            left -= moved[i];
            if (Before(owners[i], owners[first])) first = i;
        }

        if (owners.Count > 0) moved[first] += left;
    }

    /// <summary>An owner's part, rounded toward zero.</summary>
    private static long Part(long cents, Owner owner) =>
        // The product of a large balance and 10000 can pass 64 bits. Within them it is many times quicker to divide.
        Math.BigMul(cents, (long)owner.BasisPoints, out var product) == product >> 63 ? product / 10_000 : (long)((Int128)cents * owner.BasisPoints / 10_000);

    private static bool Before(Owner one, Owner other) =>
        (-one.BasisPoints, one.CreatedOrder, one.PersonId).CompareTo((-other.BasisPoints, other.CreatedOrder, other.PersonId)) < 0;
}
