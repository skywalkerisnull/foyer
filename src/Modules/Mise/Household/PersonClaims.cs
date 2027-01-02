using System.Security.Claims;
using Mise.Contracts.Household.V1;
using Mise.Server.Auth;

namespace Mise.Server.Household;

/// <summary>Who a sign-in is, as far as making them a person goes.</summary>
public sealed record SignIn(string Subject, string DisplayName, string FirstName, HouseholdRole Role);

/// <summary>
/// The pure half of making a sign-in's person: reading its claims, and naming someone new.
/// </summary>
public static class PersonClaims
{
    /// <summary>The sign-in behind a principal; null when it carries no subject.</summary>
    public static SignIn? Read(ClaimsPrincipal user)
    {
        var subject = Value(user, "sub") ?? Value(user, ClaimTypes.NameIdentifier);
        if (subject is null) return null;

        var name = Value(user, "name");
        var username = Value(user, "preferred_username");
        var firstName = Value(user, "given_name") is { } given ? FirstWord(given)
            : name is not null ? FirstWord(name)
            : username ?? FirstWord(subject);
        var role = user.HasClaim(MiseRoles.ClaimType, MiseRoles.Parent) ? HouseholdRole.Parent : HouseholdRole.Child;
        return new SignIn(subject, name ?? username ?? firstName, firstName, role);
    }

    /// <summary>A name for a new person: what they're called, whole ("Sam 2" in Foyer is "Sam 2" here), numbered ("Sam 2") when it's taken, cut to fit.</summary>
    public static string NewName(string called, IReadOnlySet<string> takenKeys)
    {
        var name = Fit(string.Join(' ', called.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } whole ? whole : "Someone", "");
        if (!takenKeys.Contains(PeopleRules.NameKey(name))) return name;
        for (var n = 2; ; n++)
        {
            var candidate = Fit(name, $" {n}");
            if (!takenKeys.Contains(PeopleRules.NameKey(candidate))) return candidate;
        }
    }

    /// <summary>The first whitespace-separated word, or "" when there is none.</summary>
    public static string FirstWord(string name) =>
        name.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) is [var first, ..] ? first : "";

    private static string Fit(string name, string suffix) =>
        (name.Length + suffix.Length > PeopleRules.NameMax ? name[..(PeopleRules.NameMax - suffix.Length)] : name) + suffix;

    private static string? Value(ClaimsPrincipal user, string type) =>
        user.FindFirst(type)?.Value is { } v && v.Trim() is { Length: > 0 } trimmed ? trimmed : null;
}
