namespace Potager.Rules;

/// <summary>A planting that was moved.</summary>
/// <param name="From">The bed it was in. Null when it was in none.</param>
/// <param name="Arrived">The first day it may have been in the next.</param>
/// <param name="Left">The last day it may have been in this one: the same, when somebody said when it moved.</param>
public sealed record Moved(Guid? From, DateOnly Arrived, DateOnly Left);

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
        foreach (var move in moves.Append(new(now, until, until)))
        {
            var to = move.Left < until ? move.Left : until;
            if (move.From is { } bed && since <= to) stays.Add(new(bed, since, to));
            if (move.Arrived > since) since = move.Arrived;
        }

        return stays;
    }
}
