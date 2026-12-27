using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Prospera.Server.Auth;

internal static class AuthSetup
{
    public const string Smart = "smart";
    public const string DefaultApiBaseUrl = "http://127.0.0.1:8080/";

    /// <summary>
    /// Browsers sign in with OIDC authorization code + PKCE into a cookie; the API takes bearer tokens only
    /// (IDN-022). One policy scheme picks between them so the API never answers with a login redirect.
    /// </summary>
    public static IServiceCollection AddProsperaAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(ProsperaAuthOptions.Section);
        services.Configure<ProsperaAuthOptions>(section);
        var o = section.Get<ProsperaAuthOptions>() ?? new ProsperaAuthOptions();
        if (string.IsNullOrWhiteSpace(o.Authority))
        {
            throw new InvalidOperationException("Auth:Authority is not configured. Prospera has no anonymous mode.");
        }

        var requiredScope = o.RequiredScope?.Trim() ?? "";
        if (o.MockSignIn == requiredScope.Length > 0)
        {
            throw new InvalidOperationException(o.MockSignIn
                ? "Auth:MockSignIn and Auth:RequiredScope are both set. A real sign-in provider has only Auth:RequiredScope, the mock one only Auth:MockSignIn."
                : "Auth:RequiredScope is not configured. Set it to the scope of Prospera's API, such as access_as_user. Only with the mock sign-in provider, set Auth:MockSignIn to true instead.");
        }

        AssistantAuth.Check(o, configuration["Api:BaseUrl"] ?? DefaultApiBaseUrl);
        services.AddSingleton<AssistantLoopback>();
        services.AddSingleton<IAuthorizationHandler, MemberHandler>();
        services.AddTransient<IClaimsTransformation, RoleClaimsTransformation>();
        services.AddScoped<CurrentPerson>();

        var authentication = services.AddAuthentication(a =>
            {
                a.DefaultScheme = Smart;
                a.DefaultChallengeScheme = Smart;
            })
            .AddPolicyScheme(Smart, "Cookie or bearer", p => p.ForwardDefaultSelector = context =>
                o.HasAssistant && IsAssistantRequest(context) ? AssistantAuth.Scheme
                : IsApiRequest(context.Request) ? JwtBearerDefaults.AuthenticationScheme
                : CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, c =>
            {
                c.Cookie.Name = "prospera.auth";
                c.Cookie.HttpOnly = true;
                c.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                c.Cookie.SameSite = SameSiteMode.Lax;
                c.ExpireTimeSpan = SessionLifetime.Longest;
                // Using the app doesn't lengthen a session: the token behind it still ends when it did.
                c.SlidingExpiration = false;
                c.AccessDeniedPath = "/denied";
                c.ForwardChallenge = OpenIdConnectDefaults.AuthenticationScheme;
                // htmx swaps fragments: without the role it gets a 403, not the denied page.
                var deny = c.Events.OnRedirectToAccessDenied;
                c.Events.OnRedirectToAccessDenied = context =>
                {
                    if (!context.Request.Headers.ContainsKey("HX-Request")) return deny(context);
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            })
            .AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, oidc =>
            {
                oidc.Authority = o.Authority;
                oidc.ClientId = o.ClientId;
                oidc.ClientSecret = string.IsNullOrEmpty(o.ClientSecret) ? null : o.ClientSecret;
                oidc.RequireHttpsMetadata = o.RequireHttpsMetadata;
                oidc.ResponseType = OpenIdConnectResponseType.Code;
                oidc.UsePkce = true;
                // Query, not form_post: the callback must not depend on JavaScript to auto-submit.
                oidc.ResponseMode = OpenIdConnectResponseMode.Query;
                // These two prove that the browser coming back is the one that left. It comes back by a plain link, so Lax reaches it;
                // the default, None, is what iPhones are strictest about. An hour, because a phone leaves the sign-in page open.
                oidc.CorrelationCookie.SameSite = SameSiteMode.Lax;
                oidc.NonceCookie.SameSite = SameSiteMode.Lax;
                oidc.RemoteAuthenticationTimeout = SignInTime;
                oidc.ProtocolValidator.NonceLifetime = SignInTime;
                oidc.SaveTokens = true;
                oidc.UseTokenLifetime = true;
                oidc.MapInboundClaims = false;
                oidc.GetClaimsFromUserInfoEndpoint = false;
                oidc.Scope.Clear();
                oidc.Scope.Add("openid");
                oidc.Scope.Add("profile");
                foreach (var scope in o.Scopes.Select(s => s.Trim()).Where(s => s is not ("" or "offline_access")))
                {
                    oidc.Scope.Add(scope);
                }
                oidc.TokenValidationParameters.NameClaimType = "name";
                oidc.TokenValidationParameters.RoleClaimType = ProsperaRoles.ClaimType;
                oidc.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                oidc.SignedOutRedirectUri = "/";
                oidc.Events.OnTokenValidated = context =>
                {
                    // No role means every page is refused: say which values came, never the token or who it was (IDN-051).
                    var values = context.Principal!.FindAll(o.RoleClaimType).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
                    if (!o.RoleMap.Values.Any(granting => granting.Any(values.Contains)))
                    {
                        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthSetup))
                            .LogWarning("A sign-in has no household role: its {RoleClaimType} claim held [{Values}], and Auth:RoleMap grants a role for none of them.",
                                o.RoleClaimType, string.Join(", ", values));
                    }

                    return Task.CompletedTask;
                };
                oidc.Events.OnTicketReceived = context =>
                {
                    var clock = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
                    SessionLifetime.Apply(context.Properties!, clock.GetUtcNow());
                    return Task.CompletedTask;
                };
                oidc.Events.OnRemoteFailure = async context =>
                {
                    // Coming back too late, twice, or in another browser is ordinary: never "your changes weren't saved".
                    context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthSetup))
                        .LogWarning("A sign-in didn't finish: {Failure}.", (context.Failure?.InnerException ?? context.Failure)?.GetType().Name);
                    var already = await context.HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    context.Response.Redirect(already.Succeeded ? "/" : "/signin-again");
                    context.HandleResponse();
                };
                if (!string.IsNullOrWhiteSpace(o.ClientCertificatePath))
                {
                    // A certificate, not a secret, proves who Prospera is at the code exchange.
                    var certificate = ClientAssertion.Load(o.ClientCertificatePath, o.ClientCertificatePassword);
                    oidc.ClientSecret = null;
                    oidc.Events.OnAuthorizationCodeReceived = async context =>
                    {
                        if (context.TokenEndpointRequest is not { } request) return;
                        var endpoint = request.TokenEndpoint is { Length: > 0 } e ? e
                            : context.Options.Configuration?.TokenEndpoint
                            ?? (await context.Options.ConfigurationManager!.GetConfigurationAsync(context.HttpContext.RequestAborted)).TokenEndpoint;
                        var clock = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
                        request.ClientSecret = null;
                        request.ClientAssertionType = ClientAssertion.Type;
                        request.ClientAssertion = ClientAssertion.Create(certificate, context.Options.ClientId!, endpoint, clock.GetUtcNow());
                    };
                }
            })
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, jwt =>
            {
                Bearer(jwt, o, o.Audience);
                if (requiredScope.Length > 0)
                {
                    jwt.Events = new JwtBearerEvents
                    {
                        OnTokenValidated = context =>
                        {
                            if (HasScope(context.Principal!, requiredScope)) return Task.CompletedTask;
                            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthSetup))
                                .LogWarning("A token was refused: it doesn't have the scope {Scope}. Either it isn't an access token, or Auth:Scopes doesn't ask for that scope.", requiredScope);
                            context.Fail("The token does not have the required scope.");
                            return Task.CompletedTask;
                        },
                    };
                }
            });

        if (o.HasAssistant) authentication.AddAssistantBearer(o);

        var member = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(new MemberRequirement()).Build();
        services.AddAuthorizationBuilder()
            .AddPolicy(ProsperaPolicies.Member, member)
            // Names its scheme, so that no cookie and no other token ever counts.
            .AddPolicy(ProsperaPolicies.Assistant, p => p.AddAuthenticationSchemes(o.HasAssistant ? AssistantAuth.Scheme : JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser().RequireClaim(ProsperaRoles.ClaimType, ProsperaRoles.Assistant))
            // Deny by default (IDN-032): anything not explicitly public needs the role.
            .SetFallbackPolicy(member);

        return services;
    }

    /// <summary>How long the sign-in page may stay open before it has to be started again.</summary>
    private static readonly TimeSpan SignInTime = TimeSpan.FromHours(1);

    /// <summary>What every bearer token is checked for, whoever it is for.</summary>
    internal static void Bearer(JwtBearerOptions jwt, ProsperaAuthOptions o, string audience)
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
        jwt.TokenValidationParameters.RoleClaimType = ProsperaRoles.ClaimType;
    }

    /// <summary>Whether a token has a scope. One <c>scp</c> claim holds them all, with spaces between; a provider may also repeat it.</summary>
    internal static bool HasScope(System.Security.Claims.ClaimsPrincipal token, string scope) =>
        token.FindAll("scp").SelectMany(c => c.Value.Split(' ')).Contains(scope, StringComparer.Ordinal);

    /// <summary>An assistant's own requests, and those its tools make to the API. Without the secret the API takes its token for a person's, and refuses it.</summary>
    private static bool IsAssistantRequest(HttpContext context) =>
        context.Request.Path.StartsWithSegments(AssistantAuth.Path)
        || (IsApiRequest(context.Request) && context.RequestServices.GetRequiredService<AssistantLoopback>().Signed(context.Request));

    /// <summary>The transcoded REST surface, native gRPC and the MCP server: bearer tokens, never a cookie or a redirect.</summary>
    public static bool IsApiRequest(HttpRequest request) =>
        request.Path.StartsWithSegments("/v1")
        || request.Path.StartsWithSegments(AssistantAuth.Path)
        || (request.Path.Value?.StartsWith("/prospera.", StringComparison.Ordinal) ?? false)
        || (request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) ?? false);
}
