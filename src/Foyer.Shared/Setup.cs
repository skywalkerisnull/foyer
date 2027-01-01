using System.Security.Claims;

namespace Foyer;

/// <summary>A part in plain words, for someone who doesn't know its name yet: "Meals", and what it's for.</summary>
public sealed record PlainWords(string Name, string What);

/// <summary>One thing a part would like settled while Foyer is being set up (ADR-0026).</summary>
/// <param name="Id">The part's id and a name that never changes: "mise.allergies". What the household says of it is kept by this.</param>
/// <param name="Title">"Any allergies?"</param>
/// <param name="Detail">What's known now, or why it's asked.</param>
/// <param name="Path">The part's own page that settles it, starting with the part's id. When a part's steps are all on one page, setup opens it; else Foyer lists them.</param>
/// <param name="Done">Whether it's settled, as far as the part can see from what's really there.</param>
/// <param name="Must">What can go wrong until it's done, in a few words. Said in place of <paramref name="Detail"/>, and then "not for us" isn't offered.</param>
/// <param name="IfYouLike">It's only offered: nothing waits for it, and it isn't counted.</param>
/// <param name="BySaying">Nothing the part keeps shows that it's done, so an adult says so, and Foyer keeps who and when.</param>
/// <param name="Feature">The feature it's part of: off, it isn't asked.</param>
public sealed record SetupStep(string Id, string Title, string Detail, string Path, bool Done = false, string? Must = null, bool IfYouLike = false, bool BySaying = false, string? Feature = null);

/// <summary>
/// What a part adds to setting Foyer up. Register one; it's asked only for adults who can open the part. It says what there is to settle and what's settled already, from its own records: it keeps nothing about setup.
/// </summary>
public interface ISetup
{
    string Module { get; }
    Task<IReadOnlyList<SetupStep>> GetAsync(ClaimsPrincipal user, CancellationToken ct);
}
