using Foyer.Host.Data;
using Foyer.Host.Parts;

namespace Foyer.Host.Home;

/// <summary>
/// What stops someone being removed, or two people being made one, from what every part said (ADR-0014). A part is named, and never what it holds: whoever
/// asks may not be able to open it.
/// </summary>
internal static class MergeRules
{
    /// <summary>Null when nothing does. A part that can't say is taken to have something.</summary>
    public static string? StopsRemoving(string name, IEnumerable<PartSaid<Yes>> holds) =>
        holds.Select(p => Silent(p) ?? (p.Answer!.Is ? $"{p.Part.Name} has something of {name}'s. Take them out of it there first." : null)).FirstOrDefault(why => why is not null);

    /// <param name="closed">Parts that open only to those let in, and not to the adult asking.</param>
    public static string? StopsMerging(string keep, string other, IEnumerable<PartSaid<Yes>> holds, IEnumerable<PartSaid<Yes>> mayMove, IReadOnlySet<string> closed)
    {
        foreach (var p in holds)
        {
            if (Silent(p) is { } silent) return silent;
            // What's theirs there would be seen by whoever they're made one with.
            if (p.Answer!.Is && closed.Contains(p.Part.Id)) return $"Only an adult who's in {p.Part.Name} can do that.";
        }

        return mayMove.Select(p => Silent(p) ?? (p.Answer!.Is ? null : $"{p.Part.Name} has things of both {keep} and {other} that can't be put together.")).FirstOrDefault(why => why is not null);
    }

    /// <summary>Everything has been moved, and the second is about to go. What still points at them would be lost with them.</summary>
    public static string? StopsFinishing(string other, IEnumerable<PartSaid<Yes>> pointsAt) =>
        pointsAt.Select(p => Silent(p) ?? (p.Answer!.Is ? $"{p.Part.Name} has just been given something of {other}'s." : null)).FirstOrDefault(why => why is not null) is { } why
            ? why + " Nothing is lost, and both are still here: do it again to finish." : null;

    /// <summary>
    /// Whether this person may agree to it. One of the two whose sign-in has moved already, when it failed half way, is still the one who asked.
    /// </summary>
    public static bool MayAnswer(MergeRequestEntity asked, Guid me) => me != asked.AskedBy && me != asked.KeepId && me != asked.OtherId;

    private static string? Silent<T>(PartSaid<T> p) where T : class =>
        p.Answer is null ? $"{p.Part.Name} can't be reached, so there's no telling what it has. Try again in a moment." : null;
}
