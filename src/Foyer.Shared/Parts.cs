using System.Security.Claims;

namespace Foyer;

public enum PartState
{
    /// <summary>Off, not installed, not open to this person, or too old for what was asked. Nothing is said about which.</summary>
    Hidden,

    /// <summary>It's on and theirs to open, but its container isn't running just now.</summary>
    NotAnswering,

    Ready,
}

/// <summary>A part as last recorded. <paramref name="SeenAt"/> is null when no container has it running; <paramref name="Files"/> changes with its stylesheets and scripts. One the home may not have (<paramref name="Withheld"/>) is never on.</summary>
public sealed record PartStatus(string Id, bool On, bool AdultsOnly, DateTimeOffset? SeenAt, IReadOnlySet<string> Features, string Files = "", bool LetInOnly = false, bool NoChildren = false, bool Withheld = false);

/// <summary>The one rule for whether a part, or a link to it, shows.</summary>
public static class PartRules
{
    /// <param name="said">What an adult has said of this person, where they have: by a part's id or a permission's.</param>
    /// <param name="silence"><see cref="PartSettings.SilenceOf"/>; what's usual when it isn't said.</param>
    public static PartState For(PartStatus? part, ClaimsPrincipal user, DateTimeOffset now, string? feature = null, IReadOnlyDictionary<string, bool>? said = null, TimeSpan? silence = null)
    {
        if (part is not { On: true } || !MayOpen(part, user.IsMember(), user.IsAdult(), said)) return PartState.Hidden;
        if (part.SeenAt is not { } seen || now - seen > (silence ?? PartSettings.Silence.Of(PartSettings.Silence.Usual))) return PartState.NotAnswering;
        return feature is null || part.Features.Contains(feature) ? PartState.Ready : PartState.Hidden;
    }

    /// <summary>What was said of this person holds, either way, but for a child in a part that isn't ready for them. Otherwise it's who the part is open to.</summary>
    public static bool MayOpen(PartStatus part, bool member, bool adult, IReadOnlyDictionary<string, bool>? said) =>
        member && (adult || !part.NoChildren) && (said is not null && said.TryGetValue(part.Id, out var letIn) ? letIn : !part.LetInOnly && (adult || !part.AdultsOnly));

    /// <summary>Whether they have it, in a part they may open.</summary>
    public static bool Has(Permission permission, bool adult, IReadOnlyDictionary<string, bool>? said) =>
        said is not null && said.TryGetValue(permission.Id, out var allowed) ? allowed : !permission.StartsOff && (adult || permission.Everyone);
}

/// <summary>Which parts there are for someone. The answer is a second or two old at most.</summary>
public interface IParts
{
    Task<PartState> StateAsync(string id, ClaimsPrincipal user, string? feature = null, CancellationToken ct = default);

    /// <summary>Whether a part is turned on, for work that belongs to no person: a module checks before each round of its own.</summary>
    Task<bool> IsOnAsync(string id, CancellationToken ct = default);
}

public static class Roles
{
    public const string Adult = "adult";
    public const string Child = "child";
    public const string ClaimType = "foyer_role";

    public static bool IsAdult(this ClaimsPrincipal user) => user.HasClaim(ClaimType, Adult);
    public static bool IsMember(this ClaimsPrincipal user) => user.IsAdult() || user.HasClaim(ClaimType, Child);

    /// <summary>The assistant's client id, on a sign-in that is one's.</summary>
    public const string AssistantClaim = "foyer_assistant";

    /// <summary>Whether it's an assistant asking for them. A part with a reason of its own to say no to one asks this.</summary>
    public static bool IsAssistant(this ClaimsPrincipal user) => user.HasClaim(c => c.Type == AssistantClaim);

    /// <summary>Whether they may do something in the part being used, by its permission's id. Worked out as each request arrives; without that, no.</summary>
    public static bool May(this ClaimsPrincipal user, string permission) => user.Identities.OfType<Allowed>().Any(a => a.Permissions.Contains(permission));
}

/// <summary>
/// What someone may do in the part they're using, put beside their sign-in for the length of a request. It's a type rather than a claim,
/// so nothing in a token or a session can say it.
/// </summary>
public sealed class Allowed(IReadOnlySet<string> permissions) : ClaimsIdentity
{
    public IReadOnlySet<string> Permissions { get; } = permissions;
}

public static class Policies
{
    /// <summary>Anyone in the household. Also what applies when nothing is said.</summary>
    public const string Member = "member";
    public const string Adult = "adult";
    /// <summary>The adults the server's <c>Foyer:RunBy</c> names, and no one else (ADR-0019).</summary>
    public const string RunsFoyer = "runs-foyer";
}
