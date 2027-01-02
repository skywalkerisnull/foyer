using System.Security.Claims;

namespace Foyer;

public enum PersonKind
{
    Adult = 1,
    Child = 2,
    Guest = 3,
}

/// <summary>Someone in the household. A row in a part may point at their id; their name, colour and the rest are read here each time.</summary>
/// <param name="Colour">1 to 5: the shell's <c>--p1</c> to <c>--p5</c>.</param>
/// <param name="Kind">Describes them. What someone may do is asked of whoever is signed in, with <c>User.May</c>.</param>
/// <param name="BirthYear">Null when nobody has said.</param>
/// <param name="SignsIn">Whether they have a sign-in now.</param>
public sealed record HomePerson(Guid Id, string Name, int Colour, PersonKind Kind, int? BirthYear, bool SignsIn);

/// <param name="Everyone">In the order the People page has them.</param>
/// <param name="Version">Another whenever any of it is: part of the key for what's worked out from people and kept.</param>
public sealed record HomePeople(IReadOnlyList<HomePerson> Everyone, string Version)
{
    public HomePerson? Find(Guid? id) => id is null ? null : Everyone.FirstOrDefault(p => p.Id == id);
}

/// <summary>
/// The people of this household, for every part and wherever it runs: the only way a part reads them (ADR-0014). They're changed through
/// Foyer's people API, as the adult asking.
/// </summary>
public interface IPeople
{
    /// <summary>Everyone, read once for each request.</summary>
    Task<HomePeople> AllAsync(CancellationToken ct = default);

    /// <summary>Whoever is asking. Null for a sign-in Foyer has no person for yet.</summary>
    Task<HomePerson?> MeAsync(ClaimsPrincipal user, CancellationToken ct = default);

    /// <summary>
    /// Whose sign-ins these are, by the subjects a part wrote down before it kept people's ids: for filling in the ids beside them as Foyer starts (step 6b of docs/design/homes-apart.md), in the home that's said.
    /// One that's nobody's any more isn't in the answer. Who is asking now is <see cref="MeAsync"/>'s.
    /// </summary>
    Task<IReadOnlyDictionary<string, Guid>> WhoseAsync(IReadOnlyCollection<string> subjects, CancellationToken ct = default);
}
