namespace Potager.Rules;

/// <summary>A planting that was moved.</summary>
/// <param name="From">The bed it was in. Null when that has been removed since, or it was in none.</param>
public sealed record Moved(Guid? From, DateOnly On);

/// <param name="To">The last day. The day it was moved it was in both, as nobody says at what time.</param>
public sealed record Stay(Guid Bed, DateOnly From, DateOnly To);

public static class Whereabouts
{
    /// <summary>Which bed something was in when.</summary>
    /// <param name="now">The one it's in.</param>
    /// <param name="moves">The first one first.</param>
    /// <param name="started">When it went in.</param>
    /// <param name="finished">When it came out, if it has.</param>
    public static IReadOnlyList<Stay> Of(Guid? now, IEnumerable<Moved> moves, DateOnly started, DateOnly? finished)
    {
        ArgumentNullException.ThrowIfNull(moves);
        var (stays, since, until) = (new List<Stay>(), started, finished ?? DateOnly.MaxValue);
        foreach (var move in moves.Append(new(now, until)))
        {
            var to = move.On < until ? move.On : until;
            if (move.From is { } bed && since <= to) stays.Add(new(bed, since, to));
            if (move.On > since) since = move.On;
        }

        return stays;
    }
}
