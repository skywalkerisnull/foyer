namespace Foyer;

/// <summary>One of a part's own people whom nobody has said is anyone in the household.</summary>
/// <param name="Id">The part's own id for them.</param>
public sealed record PartPerson(string Id, string Name);

/// <summary>
/// What a part answers about people as they're linked, merged and removed (ADR-0014). Register one if anything of the part's points at a person's
/// id; a part without one is taken to know nobody. Only Foyer's front asks, for an adult who may not be able to open the part, so an answer says no
/// more than what's here. Each is asked in a scope of its own, with nobody signed in.
/// </summary>
public interface IAboutPeople
{
    string Module { get; }

    /// <summary>
    /// Whether it holds records about someone, who then can't be removed until they've been taken out of it. Who did something, or whose job
    /// it is, isn't a record about them: that's left with nobody as they go.
    /// </summary>
    Task<bool> HoldsAsync(Guid person, CancellationToken ct);

    /// <summary>Whether anything points at someone, a record about them or not. Asked as they're about to go, once what pointed at them has been moved.</summary>
    Task<bool> PointsAtAsync(Guid person, CancellationToken ct);

    /// <summary>Its own people who aren't linked to anyone.</summary>
    Task<IReadOnlyList<PartPerson>> UnlinkedAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<PartPerson>>([]);

    /// <summary>Says one of its own people is this person. False when either is linked already, or isn't there.</summary>
    Task<bool> LinkAsync(string id, Guid person, CancellationToken ct) => Task.FromResult(false);

    /// <summary>Whether the first's records can become the second's. False when both have what only one person can.</summary>
    Task<bool> MayMoveAsync(Guid from, Guid to, CancellationToken ct) => Task.FromResult(true);

    /// <summary>
    /// Makes everything that points at the first point at the second, all of it or none. It's asked again when another part failed, so doing it twice
    /// must be the same as once.
    /// </summary>
    Task MoveAsync(Guid from, Guid to, CancellationToken ct);
}
