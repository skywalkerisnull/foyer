using Microsoft.AspNetCore.Authorization;

namespace Foyer;

/// <summary>What somebody is asked for first, "Is it still you?" (docs/design/accounts.md, "Sessions, and asking again"). Each has its words in the host.</summary>
public enum FreshFor
{
    /// <summary>Opening Prospera.</summary>
    Money,
    /// <summary>The pages that run Foyer itself.</summary>
    Running,
    Bank,
    /// <summary>A mailbox too, when there is one.</summary>
    Calendar,
    /// <summary>Who may open a part that's only for those let in.</summary>
    LettingIn,
    /// <summary>Who's an adult here.</summary>
    Adults,
    /// <summary>Which sign-in is whose.</summary>
    WhoIsWho,
    Assistant,
    /// <summary>A copy of what Prospera holds.</summary>
    Copy,
}

/// <summary>
/// They showed who they are a short while ago, and not only that they're signed in. Only where people sign in with Foyer's own accounts: elsewhere it's always met. An assistant meets it only for looking at Prospera, which somebody let it do after showing who they are.
/// </summary>
public sealed record FreshRequirement(FreshFor For) : IAuthorizationRequirement
{
    /// <summary>How long ago at most, in this one place.</summary>
    public TimeSpan Within => For is FreshFor.Money or FreshFor.Running ? TimeSpan.FromHours(12) : TimeSpan.FromMinutes(10);

    /// <summary>It's for opening something, and not for one act in it. Asked at the door, so what Foyer's own pages then ask its API for isn't asked about again.</summary>
    public bool IsToOpen => Within > TimeSpan.FromHours(1);
}

/// <summary>On an API method or a page that needs <see cref="FreshRequirement"/>, beside who may use it. A test has the whole list by name.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class FreshAttribute(FreshFor what) : Attribute, IAuthorizationRequirementData
{
    public FreshFor For => what;
    public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new FreshRequirement(what)];
}

/// <summary>On an API method that asks for it itself, and only for some of what it can do. In the same list.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class FreshSometimesAttribute(FreshFor what) : Attribute
{
    public FreshFor For => what;
}

/// <summary>How the API says "not without showing who you are again": RFC 9470's words, for any client.</summary>
public static class NotFresh
{
    private const string Error = "insufficient_user_authentication";

    public static string Says(FreshRequirement asked) => $"Bearer error=\"{Error}\", error_description=\"{asked.For}\", max_age=\"{(int)asked.Within.TotalSeconds}\"";

    /// <summary>What a refusal was for. Null when it was refused for something else.</summary>
    public static FreshFor? Read(HttpResponseMessage response)
    {
        if ((int)response.StatusCode is not (401 or 403) || !response.Headers.TryGetValues("WWW-Authenticate", out var all)) return null;
        foreach (var said in all.Where(s => s.Contains(Error, StringComparison.Ordinal)))
        {
            foreach (var what in Enum.GetValues<FreshFor>()) if (said.Contains($"error_description=\"{what}\"", StringComparison.Ordinal)) return what;
        }

        return null;
    }
}

/// <summary>The API wants them to show again who they are, which its caller's page asks for.</summary>
public sealed class ApiNotFreshException(FreshFor what) : Exception("The API wants them to show who they are again.")
{
    public FreshFor For => what;
}
