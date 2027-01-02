using Microsoft.AspNetCore.Antiforgery;
using System.Collections.Immutable;
using System.Security.Claims;
using System.Security.Cryptography;
using Foyer.Host.Auth;
using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Core;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace Foyer.Host.Accounts;

/// <summary>
/// Foyer as an OpenID Connect provider (ADR-0029, section 1): in the front, with <c>Auth:Own</c> and no <c>Auth:Authority</c>. OpenIddict has the codes, the tokens and the signatures. What's ours is who
/// is signed in, what a token says of them, and whether it's still so.
/// </summary>
internal static class ProviderSetup
{
    public const string Authorize = "/connect/authorize", Token = "/connect/token", Document = "/.well-known/openid-configuration", PublicKeys = "/.well-known/jwks";

    /// <summary>All of the provider that anybody on the internet can ask, on purpose: signing in begins before anyone is signed in. There's no other.</summary>
    public static readonly IReadOnlyList<string> Open = [Authorize, Token, Document, PublicKeys];

    /// <summary>Foyer's own scope, and who its API's tokens are for. Many homes each have an audience of their own (docs/design/accounts.md, step 13).</summary>
    public const string Scope = "foyer";

    public static readonly TimeSpan AccessLasts = TimeSpan.FromMinutes(10);

    public static bool IsHere(IConfiguration configuration, bool front) => AccountsSetup.AreHere(configuration, front) && FoyerAuthOptions.IsOwnProvider(configuration);

    public static IServiceCollection AddProvider(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAntiforgeryAdditionalDataProvider, StrictForms>();
        var at = AccountsSetup.PublicAddress(configuration);
        services.AddScoped<AccountSessions>();
        services.AddSingleton<FirstPerson.Somebody>().AddScoped<FirstPerson>().AddScoped<LetBackIn>().AddSingleton(new LetBackIn.Offer(false));
        services.AddSingleton<Runners>();
        services.AddSingleton<SigningKeys>();
        services.AddSingleton<Tidying>();
        // Its own lines name clients and addresses for every question (IDN-051).
        services.AddLogging(l => l.AddFilter("OpenIddict", LogLevel.Warning));
        services.AddAuthentication().AddCookie(AccountSessions.Scheme, c =>
        {
            (c.Cookie.Name, c.Cookie.HttpOnly, c.Cookie.SecurePolicy, c.Cookie.SameSite, c.Cookie.Path) = (AccountSessions.Cookie, true, CookieSecurePolicy.Always, SameSiteMode.Lax, "/");
            // Its row says how long.
            c.SlidingExpiration = false;
            c.Events.OnRedirectToLogin = context =>
            {
                // What was sent is lost, so they come back to the page it's on.
                var to = HttpMethods.IsGet(context.Request.Method) ? context.Request.Path + context.Request.QueryString : AccountPages.Account;
                context.Response.Redirect(SignInPages.SignIn + "?to=" + Uri.EscapeDataString(to));
                return Task.CompletedTask;
            };
        });
        // By the account's own cookie and no other way: not Foyer's, and no token.
        services.AddAuthorizationBuilder().AddPolicy(AccountPages.Policy, p => p.AddAuthenticationSchemes(AccountSessions.Scheme).RequireAuthenticatedUser());
        services.AddOpenIddict()
            .AddCore(o =>
            {
                o.UseEntityFrameworkCore().UseDbContext<AccountsDbContext>().ReplaceDefaultEntities<Guid>();
                o.ReplaceApplicationManager<OpenIddictEntityFrameworkCoreApplication<Guid>, Clients>();
            })
            .AddServer(o =>
            {
                o.SetIssuer(at);
                o.SetAuthorizationEndpointUris(Authorize[1..]).SetTokenEndpointUris(Token[1..]).SetConfigurationEndpointUris(Document[1..]).SetJsonWebKeySetEndpointUris(PublicKeys[1..]);
                o.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow().RequireProofKeyForCodeExchange();
                o.Configure(s =>
                {
                    // Plain would be no proof to whoever read the address.
                    s.CodeChallengeMethods.Clear();
                    s.CodeChallengeMethods.Add(CodeChallengeMethods.Sha256);
                });
                o.RegisterScopes(Scopes.Profile, Scopes.OfflineAccess, Scope);
                o.RegisterClaims(Claims.Name, Claims.AuthenticationTime, Claims.AuthenticationMethodReference, "sid");
                o.SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(1)).SetAccessTokenLifetime(AccessLasts).SetIdentityTokenLifetime(AccessLasts);
                // Each refresh token is good once. An answer that was lost is asked for again after half a minute (KeptSignIns), which mustn't look like a thief.
                o.SetRefreshTokenReuseLeeway(TimeSpan.FromMinutes(2));
                // Codes and refresh tokens are closed with the keys the containers share. An access token is signed and can be read, as today's is. OpenIddict wants a key to encrypt with even so: nothing uses this one.
                o.UseDataProtection().PreferDefaultAccessTokenFormat();
                o.DisableAccessTokenEncryption().AddEphemeralEncryptionKey();
                // An access or identity token is only ever checked by its signature, so it needs no row: every browser gets one of each every few minutes.
                o.AddEventHandler<GenerateTokenContext>(h => h.UseInlineHandler(c =>
                {
                    if (c.TokenType is TokenTypeIdentifiers.AccessToken or TokenTypeIdentifiers.IdentityToken) c.CreateTokenEntry = false;
                    return default;
                }).SetOrder(OpenIddictServerHandlers.Protection.CreateTokenEntry.Descriptor.Order - 1));
                // Foyer takes https from the proxy in front of it, and one on a developer's machine has none.
                o.UseAspNetCore().EnableAuthorizationEndpointPassthrough().EnableTokenEndpointPassthrough().EnableStatusCodePagesIntegration().DisableTransportSecurityRequirement();
            });
        services.AddSingleton<IConfigureOptions<OpenIddictServerOptions>>(sp => sp.GetRequiredService<SigningKeys>());
        services.AddSingleton<IPostConfigureOptions<OpenIddictServerOptions>>(sp => sp.GetRequiredService<SigningKeys>());
        services.AddSingleton<IOptionsChangeTokenSource<OpenIddictServerOptions>>(sp => sp.GetRequiredService<SigningKeys>());
        return services;
    }

    /// <summary>Before anything is answered: the keys, and Foyer as its own first client.</summary>
    public static async Task BeginProviderAsync(this WebApplication app, CancellationToken ct)
    {
        await app.Services.GetRequiredService<SigningKeys>().LookAsync(ct);
        await ModuleDatabase.InTurnAsync(app.Services, async () =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            var clients = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var foyer = new OpenIddictApplicationDescriptor
            {
                ClientId = FoyerItself.ClientId, DisplayName = "Foyer", ApplicationType = ApplicationTypes.Web, ClientType = ClientTypes.Confidential, ConsentType = ConsentTypes.Implicit,
                // It has to have one. Nobody ever knows it: Foyer proves itself another way (Clients).
                ClientSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                RedirectUris = { new Uri(AccountsSetup.PublicAddress(app.Configuration), "signin-oidc") },
                Permissions =
                {
                    Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken, Permissions.ResponseTypes.Code,
                    Permissions.Scopes.Profile, Permissions.Prefixes.Scope + Scope,
                },
                Requirements = { Requirements.Features.ProofKeyForCodeExchange },
            };
            if (await clients.FindByClientIdAsync(FoyerItself.ClientId, ct) is { } there) await clients.UpdateAsync(there, foyer, ct);
            else await clients.CreateAsync(foyer, ct);
        }, ct);
    }

    /// <summary>Goes before who's asking is worked out, as OpenIddict answers there.</summary>
    public static void UseProvider(this WebApplication app)
    {
        var (at, limits, keys) = (AccountsSetup.PublicAddress(app.Configuration), app.Services.GetRequiredService<RequestLimits>(), app.Services.GetRequiredService<SigningKeys>());
        app.Use(async (context, next) =>
        {
            // As OpenIddict compares them: it takes one with a slash at its end too.
            var path = context.Request.Path.Value!.TrimEnd('/');
            if (Open.FirstOrDefault(o => o.Equals(path, StringComparison.OrdinalIgnoreCase)) is not { } which)
            {
                await next(context);
                return;
            }

            // A picture on another site's page can't sign anybody in, and would use up what the home's address has.
            if (which == Authorize && !RequestLimits.IsPage(context.Request))
            {
                if (context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            if (limits.OfProvider(context, which == Authorize) is { } counted && limits.Take(counted) is { } wait)
            {
                await RequestLimitsPipeline.RefuseAsync(context, wait);
                return;
            }

            // A container asks for these by the front's inside address. What they say is at the public one, whoever asks.
            if (which != Authorize) (context.Request.Scheme, context.Request.Host) = (at.Scheme, new HostString(at.Authority));
            await keys.LookAsync(context.RequestAborted);
            await next(context);
        });
    }

    public static void MapProvider(this WebApplication app)
    {
        app.MapSignIn();
        app.MapFirst();
        if (app.Services.GetRequiredService<LetBackIn.Offer>().Yes) app.MapInvitation();
        app.MapAccount();
        app.MapGet(Authorize, AuthorizeAsync).AllowAnonymous();
        // No form of a page: whoever asks proves which program it is.
        app.MapPost(Token, TokenAsync).AllowAnonymous().DisableAntiforgery();
    }

    /// <summary>OpenIddict has checked the client, its return address and its proof key by now.</summary>
    private static async Task<IResult> AuthorizeAsync(HttpContext http, AccountSessions sessions, LetBackIn letting, TimeProvider clock, CancellationToken ct)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("OpenIddict didn't see this one.");
        var found = await sessions.OfAsync(http, ct);
        // An account that never got its place is gone, and its session with it.
        try
        {
            if (found is { } one && !await letting.SettleAsync(one.Account, ct)) found = null;
        }
        catch (LetBackIn.NotYetException e)
        {
            return request.HasPromptValue(PromptValues.None) ? Refused(Errors.InteractionRequired) : SignInPages.Wait(http, new(Waits.ForWhoeverLetThemIn, e.Lasts, 0, false), "/");
        }

        var again = request.HasPromptValue(PromptValues.Login) || (request.MaxAge is { } most && found is { } f && clock.GetUtcNow() - f.Session.ProvedAt > TimeSpan.FromSeconds(most));
        if (found is not { } who || again)
        {
            if (request.HasPromptValue(PromptValues.None)) return Refused(Errors.LoginRequired);
            // Back here afterwards, without having to be asked again: that they've just shown it is what the token then says.
            var query = http.Request.Query.Where(q => q.Key != Parameters.Prompt).SelectMany(q => q.Value, (q, v) => KeyValuePair.Create(q.Key, v));
            var back = Authorize + QueryString.Create(query);
            // It's them as far as this browser knows, and Foyer says what it's for: asked as "Is it still you?", and their session goes on.
            if (found is not null && AskingAgain.Words(http.Request.Query[AskingAgain.About]) is not null) return Results.LocalRedirect(QueryHelpers.AddQueryString(AccountPages.Still, "to", back));
            return Results.LocalRedirect(QueryHelpers.AddQueryString(SignInPages.SignIn, new Dictionary<string, string?> { ["to"] = back, ["again"] = found is null ? null : "1" }));
        }

        if (AccountPages.Before(who.Session, who.Account) is { } first) return request.HasPromptValue(PromptValues.None) ? Refused(Errors.InteractionRequired) : Results.LocalRedirect(first);
        return Results.SignIn(Says(who.Session, who.Account, request.GetScopes(), clock), null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>OpenIddict has checked the client and its code or refresh token, each good once. Here it's asked whether the account and the session still stand, and what they're called now.</summary>
    private static async Task<IResult> TokenAsync(HttpContext http, AccountSessions sessions, Tidying tidying, TimeProvider clock, CancellationToken ct)
    {
        var given = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal;
        if (given is null || AccountSessions.Id(given) is not { } id || await sessions.StandsAsync(id, ct) is not { } who || who.Account.Subject != given.GetClaim(Claims.Subject)) return Refused(Errors.InvalidGrant);
        await tidying.NowAndThenAsync(http.RequestServices, ct);
        var says = Says(who.Session, who.Account, given.GetScopes(), clock);
        // One sign-in's tokens belong together: one used twice ends them all.
        says.SetAuthorizationId(given.GetAuthorizationId());
        return Results.SignIn(says, null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static IResult Refused(string why) => Results.Forbid(new AuthenticationProperties(new Dictionary<string, string?> { [OpenIddictServerAspNetCoreConstants.Properties.Error] = why }), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    /// <summary>All a token says: who, what they're called, which session, and when and how they last showed it. Never adult or child, which is the home's to say, and no username, which anybody can choose.</summary>
    private static ClaimsPrincipal Says(SessionEntity session, Account account, ImmutableArray<string> scopes, TimeProvider clock)
    {
        var who = new ClaimsIdentity("foyer", Claims.Name, null);
        who.SetClaim(Claims.Subject, account.Subject).SetClaim(Claims.Name, account.Name).SetClaim("sid", session.Id.ToString("N"))
            .SetClaim(Claims.AuthenticationTime, session.ProvedAt.ToUnixTimeSeconds()).SetClaims(Claims.AuthenticationMethodReference, [.. session.Methods.Where(m => m != AccountSessions.CameBack)]);
        who.SetScopes(scopes);
        // Only a token that was asked for with Foyer's scope is for its API.
        if (scopes.Contains(Scope)) who.SetResources(FoyerAuthOptions.OwnAudience);
        who.SetDestinations(static _ => [Destinations.AccessToken, Destinations.IdentityToken]);
        var left = session.EndsAt - clock.GetUtcNow();
        who.SetRefreshTokenLifetime(left > TimeSpan.FromMinutes(1) ? left : TimeSpan.FromMinutes(1));
        return new ClaimsPrincipal(who);
    }

    /// <summary>OpenIddict's clients. Foyer itself shows a word made with the keys its containers share, where another shows a secret it was given.</summary>
    internal sealed class Clients(IOpenIddictApplicationCache<OpenIddictEntityFrameworkCoreApplication<Guid>> cache, ILogger<OpenIddictApplicationManager<OpenIddictEntityFrameworkCoreApplication<Guid>>> log,
        IOptionsMonitor<OpenIddictCoreOptions> options, IOpenIddictApplicationStore<OpenIddictEntityFrameworkCoreApplication<Guid>> store, FoyerItself foyer)
        : OpenIddictApplicationManager<OpenIddictEntityFrameworkCoreApplication<Guid>>(cache, log, options, store)
    {
        public override ValueTask<bool> ValidateClientSecretAsync(OpenIddictEntityFrameworkCoreApplication<Guid> application, string secret, CancellationToken cancellationToken = default) =>
            application.ClientId == FoyerItself.ClientId ? new(foyer.Is(secret)) : base.ValidateClientSecretAsync(application, secret, cancellationToken);
    }

    /// <summary>What's over is cleared as somebody signs in or stays signed in, once an hour at most. Nothing looks for it by the clock.</summary>
    internal sealed class Tidying(TimeProvider clock, ILogger<Tidying> log)
    {
        private long last = long.MinValue;

        public async Task NowAndThenAsync(IServiceProvider services, CancellationToken ct)
        {
            var (before, now) = (Volatile.Read(ref last), clock.GetTimestamp());
            if ((before != long.MinValue && clock.GetElapsedTime(before) < TimeSpan.FromHours(1)) || Interlocked.CompareExchange(ref last, now, before) != before) return;
            try
            {
                // A used refresh token is kept for a day, so that using it again is known for what it is. After that it's only refused.
                var yesterday = clock.GetUtcNow().AddDays(-1);
                await services.GetRequiredService<IOpenIddictTokenManager>().PruneAsync(yesterday, ct);
                await services.GetRequiredService<IOpenIddictAuthorizationManager>().PruneAsync(yesterday, ct);
                await services.GetRequiredService<AccountSessions>().TidyAsync(ct);
                await services.GetRequiredService<KnownDevices>().TidyAsync(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning("What's over among the accounts' sessions couldn't be cleared: {Kind}.", e.GetType().Name);
            }
        }
    }
}
