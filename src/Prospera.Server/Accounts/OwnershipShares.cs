using Prospera.Server.Data;

namespace Prospera.Server.Accounts;

/// <summary>One owner's part of an account, with what settles a tie between equal shares.</summary>
public sealed record Share(Guid PersonId, int BasisPoints, DateTimeOffset PersonCreatedAt)
{
    /// <summary>An account's shares; they must have been loaded with their people.</summary>
    public static IReadOnlyList<Share> Of(AccountEntity account) =>
        [.. account.Shares.Select(s => new Share(s.PersonId, s.BasisPoints, s.Person.CreatedAt))];
}

/// <summary>Divides an amount between an account's owners so that the parts always add up to it.</summary>
public static class OwnershipShares
{
    public const int Whole = 10_000;

    /// <summary>Everyone alike, the people in the order they were added.</summary>
    public static IReadOnlyList<Share> Equal(IReadOnlyList<Guid> people) => [.. people.Select((id, i) => new Share(id, Whole / people.Count, DateTimeOffset.UnixEpoch.AddTicks(i)))];

    /// <summary>
    /// Each owner's part, rounded toward zero to a cent. The cents left over go to the largest share, or to the person created
    /// first when shares tie.
    /// </summary>
    public static IReadOnlyDictionary<Guid, long> Split(long cents, IReadOnlyList<Share> shares)
    {
        // 128 bits: the product of a large balance and 10000 can pass 64.
        var parts = shares.ToDictionary(s => s.PersonId, s => (long)((Int128)cents * s.BasisPoints / Whole));
        var first = shares.OrderByDescending(s => s.BasisPoints).ThenBy(s => s.PersonCreatedAt).ThenBy(s => s.PersonId).First();
        parts[first.PersonId] += cents - parts.Values.Sum();
        return parts;
    }
}
