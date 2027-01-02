using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Auth;

/// <summary>What a sign-in itself says somebody is.</summary>
internal enum TokenSays
{
    /// <summary>Nothing that <c>Auth:RoleMap</c> knows: they aren't let in (IDN-032).</summary>
    Nobody,
    Child,
    Adult,
    /// <summary>It's one of Foyer's own accounts (ADR-0029), whose tokens have no role: the membership says it alone.</summary>
    LeftToTheHome,
}

/// <summary>Somebody's membership of a home, as far as it says what they are there.</summary>
internal readonly record struct Place(short Kind, DateOnly? EndsOn)
{
    /// <summary>The last day is still theirs.</summary>
    public bool IsOver(DateOnly today) => EndsOn < today;
}

/// <summary>
/// What whoever asks is in the home that's asked for (ADR-0014, step 7): an adult, a child or nobody. The lower of their membership and what their sign-in says holds, so a mistake in either can only
/// take away. It's worked out for each request. Nothing of it is in the session's cookie, and a <see cref="Roles.ClaimType"/> that came from outside counts for nothing.
/// </summary>
internal sealed class PlaceHere(IOptionsMonitor<FoyerAuthOptions> options, PartsStore parts, IZones zones, Homes homes, TimeProvider clock)
{
    /// <param name="known">Whether they're somebody here.</param>
    /// <param name="takesNew">
    /// One who isn't anybody here yet is what their sign-in says, until they've said who they are or are added. Only where there's one home: whoever can sign in belongs in it. Where there are
    /// several a sign-in says nothing of which, so they're nobody until somebody lets them in.
    /// </param>
    /// <param name="place">Null when they have no membership.</param>
    internal static string? RoleOf(TokenSays said, bool known, bool takesNew, Place? place, DateOnly today)
    {
        if (said == TokenSays.Nobody) return null;
        if (!known) return !takesNew ? null : said switch { TokenSays.Adult => Roles.Adult, TokenSays.Child => Roles.Child, _ => null };
        if (place is not { } there || there.IsOver(today)) return null;
        return there.Kind switch
        {
            MembershipEntity.Adult => said == TokenSays.Child ? Roles.Child : Roles.Adult,
            MembershipEntity.Child => Roles.Child,
            // A guest's way in isn't built yet.
            _ => null,
        };
    }

    /// <summary>By the home's own clock.</summary>
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zones.Home).DateTime);

    /// <summary>What an account with this membership is in a home, by that home's own clock.</summary>
    public string? RoleIn(Guid home, TokenSays said, Place there)
    {
        using var _ = CurrentHome.Be(home);
        return RoleOf(said, known: true, takesNew: false, there, Today);
    }

    /// <summary>By configuration (IDN-030). Said to be both, they're an adult.</summary>
    public TokenSays Said(ClaimsPrincipal user)
    {
        var o = options.CurrentValue;
        var values = user.FindAll(o.RoleClaimType).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        return Has(Roles.Adult) ? TokenSays.Adult : Has(Roles.Child) ? TokenSays.Child : TokenSays.Nobody;

        bool Has(string role) => o.RoleMap.TryGetValue(role, out var granting) && granting.Any(values.Contains);
    }

    /// <summary>Who signed in, with what they are here. What's given is left as it was: it may be on its way into a cookie.</summary>
    /// <exception cref="PartsUnknownException">The database doesn't answer, and hasn't for a while.</exception>
    public async Task<ClaimsPrincipal> InHomeAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var (bare, said) = Bare(user);
        if (said == TokenSays.Nobody || PeopleRules.Read(bare) is not { } read) return bare;
        var (known, place) = await parts.PlaceAsync(read with { IsAdult = said == TokenSays.Adult }, ct);
        return With(bare, RoleOf(said, known, homes.OnlyOne, place, Today));
    }

    /// <summary>What their sign-in alone says, for the page that says something's wrong and for the way out, while nobody can say what they are here.</summary>
    public ClaimsPrincipal Unasked(ClaimsPrincipal user)
    {
        var (bare, said) = Bare(user);
        return With(bare, RoleOf(said, known: false, homes.OnlyOne, null, default));
    }

    private (ClaimsPrincipal Bare, TokenSays Said) Bare(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return (user, TokenSays.Nobody);
        var said = Said(user);
        // Cloned as a whole it would share its identities with what was given.
        var bare = new ClaimsPrincipal(user.Identities.Select(i => i.Clone()));
        foreach (var identity in bare.Identities) foreach (var claim in identity.FindAll(Roles.ClaimType).ToList()) identity.RemoveClaim(claim);
        return (bare, said);
    }

    private static ClaimsPrincipal With(ClaimsPrincipal bare, string? role)
    {
        if (role is not null) ((ClaimsIdentity)bare.Identity!).AddClaim(new Claim(Roles.ClaimType, role));
        return bare;
    }
}

/// <summary>Works it out for each request, as soon as it's known which home it's for and who it's from. Until then nobody is anything, so what's forgotten here is closed.</summary>
internal sealed class PlaceGate(RequestDelegate next, PlaceHere place)
{
    /// <summary>It couldn't be worked out, so <see cref="WhoGate"/> shows nothing of the home's.</summary>
    public const string Unknown = "foyer.place.unknown";

    public async Task InvokeAsync(HttpContext context)
    {
        // The health checks and the like are no home's.
        if (CurrentHome.IdOrNone is not null && context.User.Identity?.IsAuthenticated == true)
        {
            try
            {
                context.User = await place.InHomeAsync(context.User, context.RequestAborted);
            }
            catch (PartsUnknownException) when (context.GetEndpoint()?.Metadata is { } at && (at.GetMetadata<IAllowAnonymous>() is not null || at.GetMetadata<BeforeSayingWhoAttribute>() is not null))
            {
                context.User = place.Unasked(context.User);
                context.Items[Unknown] = true;
            }
        }

        await next(context);
    }
}
