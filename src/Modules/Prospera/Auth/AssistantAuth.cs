using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.AspNetCore.Authentication;

namespace Prospera.Server.Auth;

/// <summary>
/// On an API method that an AI assistant's tool may call (ADR-0004). It only reads: a test checks that it changes no row, and
/// another has the whole list by name.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class AssistantMayReadAttribute : Attribute;

/// <summary>
/// How the API knows that a call comes from a tool of this very process: a secret made at start-up, that nothing writes down. An
/// assistant's token on its own opens nothing in the API.
/// </summary>
internal sealed class AssistantLoopback
{
    public const string Header = "X-Prospera-Assistant";

    private readonly byte[] secret = Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    public void Sign(HttpRequestMessage request) => request.Headers.Add(Header, Encoding.ASCII.GetString(secret));

    public bool Signed(HttpRequest request) =>
        request.Headers[Header] is [{ Length: > 0 } given] && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), secret);
}

/// <summary>An adult, or an assistant's tool on a method marked <see cref="AssistantMayReadAttribute"/>.</summary>
internal sealed class MemberRequirement : IAuthorizationRequirement;

internal sealed class MemberHandler(AssistantLoopback loopback) : AuthorizationHandler<MemberRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, MemberRequirement requirement)
    {
        var allowed = context.User.IsAssistant()
            ? context.Resource is HttpContext http && loopback.Signed(http.Request) && http.GetEndpoint()?.Metadata.GetMetadata<AssistantMayReadAttribute>() is not null
            : context.User.HasClaim(ProsperaRoles.ClaimType, ProsperaRoles.Member);
        if (allowed) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>AI assistants' tokens: another audience, scope and client than the pages', and a role that opens only <c>/prospera/mcp</c>.</summary>
internal static class AssistantAuth
{
    public const string Scheme = "assistant";

    /// <summary>Says where to sign in. Of its own name, beside the one of Foyer's server for assistants.</summary>
    public const string SignInScheme = "assistant-sign-in";
    public const string Path = "/prospera/mcp";
    /// <summary>The claim that says so. Only the assistants' own sign-in gives it, and it isn't one of Foyer's roles.</summary>
    public const string ClaimType = "prospera_role";

    public static bool IsAssistant(this ClaimsPrincipal user) => user.HasClaim(ClaimType, ProsperaRoles.Assistant);

    /// <summary>Stops the start when the settings would let an assistant's token be taken for a person's, or its calls leave this machine.</summary>
    public static void Check(ProsperaAuthOptions o, string apiBaseUrl)
    {
        if (o.InventedData && !o.MockSignIn) throw new InvalidOperationException("Auth:InventedData is only for the mock sign-in provider. Take it out.");
        if (!o.HasAssistant) return;
        if (o.MockSignIn && !o.InventedData)
        {
            throw new InvalidOperationException("The mock sign-in provider gives anyone an assistant's token for any name. Set Auth:InventedData to true if everything in this Prospera is invented. Otherwise leave out Auth:AssistantAudience, or use a real provider.");
        }

        if (string.IsNullOrWhiteSpace(o.AssistantScope) || string.IsNullOrWhiteSpace(o.AssistantClientId))
        {
            throw new InvalidOperationException("Auth:AssistantAudience is set, so Auth:AssistantScope and Auth:AssistantClientId must be too.");
        }

        if (o.AssistantAudience == o.Audience || o.AssistantAudience == o.ClientId || o.AssistantClientId == o.ClientId)
        {
            throw new InvalidOperationException("Auth:AssistantAudience and Auth:AssistantClientId must not be those of the pages and the API: an assistant's token would open them.");
        }

        if (!Uri.TryCreate(apiBaseUrl, UriKind.Absolute, out var api) || !api.IsLoopback)
        {
            throw new InvalidOperationException("Auth:AssistantAudience is set, so Self:BaseUrl must be this machine's own address, such as http://127.0.0.1:8080/.");
        }
    }

    public static AuthenticationBuilder AddAssistantBearer(this AuthenticationBuilder builder, ProsperaAuthOptions o) =>
        builder.AddJwtBearer(Scheme, jwt =>
        {
            Bearer(jwt, o, o.AssistantAudience);
            // Says where to sign in (RFC 9728).
            jwt.ForwardChallenge = SignInScheme;
            jwt.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    if (Refusal(context.Principal!, o) is { } reason)
                    {
                        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AssistantAuth)).LogWarning("An assistant's token was refused: {Reason}", reason);
                        context.Fail(reason);
                        return Task.CompletedTask;
                    }

                    var identity = (ClaimsIdentity)context.Principal!.Identity!;
                    foreach (var claim in identity.FindAll(c => c.Type is ClaimType or ProsperaRoles.ClaimType).ToList()) identity.RemoveClaim(claim);
                    // Never one of the household's, whatever the token says.
                    identity.AddClaim(new Claim(ClaimType, ProsperaRoles.Assistant));
                    return Task.CompletedTask;
                },
            };
        });

    /// <summary>What is wrong with a token whose issuer, signature, audience and dates are right; null when nothing is.</summary>
    internal static string? Refusal(ClaimsPrincipal token, ProsperaAuthOptions o)
    {
        if (!HasScope(token, o.AssistantScopeName)) return "it doesn't have the scope in Auth:AssistantScope.";
        if (token.FindFirst("azp")?.Value != o.AssistantClientId) return "it wasn't issued to the client in Auth:AssistantClientId.";
        if (token.HasClaim("aud", o.Audience) || token.HasClaim("aud", o.ClientId)) return "it is for the pages or the API as well.";
        var values = token.FindAll(o.RoleClaimType).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        return o.RoleMap.GetValueOrDefault(ProsperaRoles.Member, []).Any(values.Contains) ? null : "the person has no household role in it.";
    }

    /// <summary>What every assistant's token is checked for.</summary>
    private static void Bearer(JwtBearerOptions jwt, ProsperaAuthOptions o, string audience)
    {
        jwt.Authority = o.Authority;
        jwt.Audience = audience;
        jwt.RequireHttpsMetadata = o.RequireHttpsMetadata;
        jwt.MapInboundClaims = false;
        jwt.TokenValidationParameters.ValidateIssuer = true;
        jwt.TokenValidationParameters.ValidateAudience = true;
        jwt.TokenValidationParameters.ValidateLifetime = true;
        jwt.TokenValidationParameters.ClockSkew = TimeSpan.FromMinutes(1);
        jwt.TokenValidationParameters.NameClaimType = "name";
        jwt.TokenValidationParameters.RoleClaimType = ClaimType;
    }

    /// <summary>Whether a token has a scope. One <c>scp</c> claim holds them all, with spaces between; a provider may also repeat it.</summary>
    internal static bool HasScope(ClaimsPrincipal token, string scope) =>
        token.FindAll("scp").SelectMany(c => c.Value.Split(' ')).Contains(scope, StringComparer.Ordinal);
}
