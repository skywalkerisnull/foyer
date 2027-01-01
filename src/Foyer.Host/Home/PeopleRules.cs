using System.Security.Claims;

namespace Foyer.Host.Home;

/// <summary>Who a sign-in is, as far as linking it to a person goes.</summary>
/// <param name="Subject">Who it is to this registration of Foyer.</param>
/// <param name="Issuer">The provider that vouches for it.</param>
/// <param name="Username">What they type to sign in, for people to recognise. Nothing is decided by it, and it's never logged.</param>
/// <param name="ObjectId">Entra's "oid": the same whatever they sign in to. Null when the provider gives none.</param>
public sealed record SignIn(string Subject, string FirstName, bool IsAdult, string? Issuer = null, string? ObjectId = null, string? Username = null);

public static class PeopleRules
{
    public const int NameMax = 40;
    public const int Colours = 5;

    public static string NameKey(string name) => name.Trim().ToLowerInvariant();

    /// <summary>The least used colour, the first of them when there are several.</summary>
    public static short NextColour(IEnumerable<short> used)
    {
        var counts = used.CountBy(c => c).ToDictionary();
        return (short)Enumerable.Range(1, Colours).MinBy(c => counts.GetValueOrDefault((short)c));
    }

    public static SignIn? Read(ClaimsPrincipal user)
    {
        if ((Value(user, "sub") ?? Value(user, ClaimTypes.NameIdentifier)) is not { } subject) return null;
        return new SignIn(subject, FirstWord(Value(user, "given_name") ?? Value(user, "name") ?? Value(user, "preferred_username") ?? subject), user.IsAdult(), IssuerOf(user), Value(user, "oid"), Value(user, "preferred_username") ?? Value(user, "upn") ?? Value(user, "email"));
    }

    /// <summary>The session's cookie keeps no "iss" claim, but each claim in it says who issued it.</summary>
    private static string? IssuerOf(ClaimsPrincipal user) =>
        Value(user, "iss") ?? (user.FindFirst("sub")?.Issuer is { Length: > 0 } issuer && issuer != ClaimsIdentity.DefaultIssuer ? issuer : null);

    /// <summary>0 is "not said".</summary>
    public static bool IsBirthYear(int year, int thisYear) => year == 0 || (year >= 1900 && year <= thisYear);

    /// <summary>A name for a new person: the first name, numbered ("Sam 2") when it's taken, cut to fit.</summary>
    public static string NewName(string firstName, IReadOnlySet<string> takenKeys)
    {
        var name = Fit(FirstWord(firstName) is { Length: > 0 } word ? word : "Someone", "");
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? name : Fit(name, $" {n}");
            if (!takenKeys.Contains(NameKey(candidate))) return candidate;
        }
    }

    public static string FirstWord(string name) => name.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) is [var first, ..] ? first : "";

    private static string Fit(string name, string suffix) => (name.Length + suffix.Length > NameMax ? name[..(NameMax - suffix.Length)] : name) + suffix;

    private static string? Value(ClaimsPrincipal user, string type) => user.FindFirst(type)?.Value.Trim() is { Length: > 0 } v ? v : null;
}
