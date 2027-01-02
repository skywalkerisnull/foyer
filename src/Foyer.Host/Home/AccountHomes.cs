using System.Security.Claims;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Home;

/// <summary>A home somebody is in.</summary>
public sealed record HomeOf(Guid Id, string Name);

/// <summary>
/// Which homes an account is in, and which of them a sign-in is for (ADR-0028, section 1). It's the one question asked across homes, and the database answers it with a function.
/// Nobody asks it while there's one home.
/// </summary>
internal sealed class AccountHomes(Homes homes, PlaceHere place, IOptionsMonitor<CookieAuthenticationOptions> cookies, IServiceScopeFactory scopes)
{
    /// <summary>In the session's closed ticket: the home it's for. Empty when none was chosen. One from before this has none at all, and is for the first home.</summary>
    internal const string Item = "foyer.home";

    /// <summary>In a browser whose account is in several: which was open last. It only says what to open after signing in, and only if they're still in it.</summary>
    private const string LastCookie = "__Host-foyer.last-home";
    private const string TokensHome = "foyer.token.home";

    /// <summary>The claim that says which home a token is for.</summary>
    public const string Claim = "home";

    /// <summary>Those they have a place in today, the oldest first. What their sign-in says can only take away, as in <see cref="PlaceHere"/>.</summary>
    public async Task<IReadOnlyList<HomeOf>> OfAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var said = place.Said(user);
        return said == TokenSays.Nobody || PeopleRules.Read(user) is not { } who ? [] : await OfAsync(who.Issuer, who.Subject, who.ObjectId, said, ct);
    }

    /// <summary>The same, for one who is known by other than a sign-in to a home.</summary>
    public async Task<IReadOnlyList<HomeOf>> OfAsync(string? issuer, string subject, string? objectId, TokenSays said, CancellationToken ct)
    {
        List<HomeOfAccount> found;
        using (CurrentHome.None())
        {
            await using var scope = scopes.CreateAsyncScope();
            found = await scope.ServiceProvider.GetRequiredService<HomeDbContext>().HomesOf(issuer, subject, objectId).OrderBy(h => h.CreatedAt).ThenBy(h => h.Id).ToListAsync(ct);
        }

        return [.. found.Where(h => homes.Has(h.Id) && place.RoleIn(h.Id, said, new(h.Kind, h.EndsOn)) is not null).Select(h => new HomeOf(h.Id, h.Name))];
    }

    /// <summary>The home that's asked in, for somebody in others as well. Null for anyone else: there's nothing to tell apart.</summary>
    public async Task<HomeOf?> IfInSeveralAsync(Guid person, CancellationToken ct)
    {
        if (homes.OnlyOne) return null;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        if (await db.SignIns.AsNoTracking().FirstOrDefaultAsync(s => s.PersonId == person, ct) is not { } known) return null;
        var theirs = await OfAsync(known.Issuer, known.Subject, known.ObjectId, TokenSays.LeftToTheHome, ct);
        return theirs.Count > 1 ? theirs.FirstOrDefault(h => h.Id == CurrentHome.Id) : null;
    }

    /// <summary>The home of a browser's session, as its ticket has it. Null for one that's signed out, or that has yet to choose.</summary>
    public (bool SignedIn, Guid? Home) OfSession(HttpContext context)
    {
        var options = cookies.Get(CookieAuthenticationDefaults.AuthenticationScheme);
        if (options.CookieManager.GetRequestCookie(context, options.Cookie.Name!) is not { } cookie || options.TicketDataFormat.Unprotect(cookie)?.Properties is not { } session) return (false, null);
        return (true, OfTicket(session));
    }

    private Guid? OfTicket(AuthenticationProperties session) => !session.Items.TryGetValue(Item, out var said) ? homes.One : Guid.TryParse(said, out var home) && homes.Has(home) ? home : null;

    public static void Write(AuthenticationProperties session, Guid? home) => session.Items[Item] = home?.ToString("N") ?? "";

    /// <summary>As somebody signs in: their only home, or the one last open on this device. Null when they're to choose, or are in none.</summary>
    public async Task<Guid?> ToOpenAsync(HttpContext context, ClaimsPrincipal user)
    {
        if (homes.OnlyOne) return homes.One;
        var theirs = await OfAsync(user, context.RequestAborted);
        return theirs is [var only] ? only.Id : Guid.TryParse(context.Request.Cookies[LastCookie], out var last) && theirs.Any(h => h.Id == last) ? last : null;
    }

    public static void Remember(HttpContext context, Guid home) => context.Response.Cookies.Append(LastCookie, home.ToString("N"),
        new CookieOptions { Path = "/", MaxAge = TimeSpan.FromDays(365), HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax });

    /// <summary>
    /// The home a token is for, noted for the rest of the request: the one it names, or else its account's only one. Of several none is guessed. Whether they're in the one it names is looked at
    /// where everybody's place is (<see cref="PlaceGate"/>).
    /// </summary>
    public async Task<Guid?> OfTokenAsync(HttpContext context, ClaimsPrincipal user)
    {
        // Where the home is known already, a call of ours is being passed on with their token.
        if (CurrentHome.IdOrNone is { } known) return known;
        Guid? home = null;
        if (user.FindFirst(Claim) is { } said) home = Guid.TryParse(said.Value, out var named) && homes.Has(named) ? named : null;
        else if (await OfAsync(user, context.RequestAborted) is [var only]) home = only.Id;
        context.Items[TokensHome] = home;
        return home;
    }

    public static Guid? Noted(HttpContext context) => context.Items.TryGetValue(TokensHome, out var home) ? home as Guid? : null;
}
