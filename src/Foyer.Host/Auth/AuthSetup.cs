using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Foyer.Host.Auth;

internal static class AuthSetup
{
    public const string Smart = "smart";

    /// <summary>
    /// Browsers sign in with OIDC authorization code + PKCE into a cookie; the API takes bearer tokens only
    /// (IDN-022). One policy scheme picks between them so the API never answers with a login redirect.
    /// </summary>
    public static IServiceCollection AddFoyerAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(FoyerAuthOptions.Section);
        services.Configure<FoyerAuthOptions>(section);
        var o = section.Get<FoyerAuthOptions>() ?? new FoyerAuthOptions();
        if (string.IsNullOrWhiteSpace(o.Authority))
        {
            throw new InvalidOperationException("Auth:Authority is not configured. Foyer has no anonymous mode.");
        }

        services.AddTransient<IClaimsTransformation, RoleClaimsTransformation>();

        services.AddAuthentication(a =>
            {
                a.DefaultScheme = Smart;
                a.DefaultChallengeScheme = Smart;
            })
            .AddPolicyScheme(Smart, "Cookie or bearer", p => p.ForwardDefaultSelector = context =>
                IsApiRequest(context.Request)
                    ? JwtBearerDefaults.AuthenticationScheme
                    : CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, c =>
            {
                c.Cookie.Name = "foyer.auth";
                c.Cookie.HttpOnly = true;
                c.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                c.Cookie.SameSite = SameSiteMode.Lax;
                c.AccessDeniedPath = "/denied";
                c.ForwardChallenge = OpenIdConnectDefaults.AuthenticationScheme;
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
                oidc.SaveTokens = true;
                oidc.UseTokenLifetime = true;
                oidc.MapInboundClaims = false;
                oidc.GetClaimsFromUserInfoEndpoint = false;
                oidc.Scope.Clear();
                oidc.Scope.Add("openid");
                oidc.Scope.Add("profile");
                foreach (var scope in o.Scopes.Where(s => !string.IsNullOrWhiteSpace(s)))
                {
                    oidc.Scope.Add(scope.Trim());
                }
                oidc.TokenValidationParameters.NameClaimType = "name";
                oidc.TokenValidationParameters.RoleClaimType = Roles.ClaimType;
                oidc.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                oidc.SignedOutRedirectUri = "/";
                // Link the sign-in to its person as it arrives (by first name, else a new person).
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

                    return Home.PersonDirectory.ClaimOnSignInAsync(context);
                };
                if (!string.IsNullOrWhiteSpace(o.ClientCertificatePath))
                {
                    // A certificate, not a secret, proves who Foyer is at the code exchange.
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
                // A page being swapped in can't follow a redirect to another site: tell htmx to go there as a page.
                oidc.Events.OnRedirectToIdentityProvider = context =>
                {
                    if (context.Request.Headers.ContainsKey("HX-Request"))
                    {
                        var back = HttpMethods.IsGet(context.Request.Method) ? context.Request.PathBase + context.Request.Path + context.Request.QueryString
                            : Uri.TryCreate(context.Request.Headers.Referer, UriKind.Absolute, out var from) ? from.PathAndQuery : "/";
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.Headers["HX-Redirect"] = back;
                        // The answer is that header: no error page in its place.
                        if (context.HttpContext.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
                        context.HandleResponse();
                    }

                    return Task.CompletedTask;
                };
            })
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, jwt =>
            {
                jwt.Authority = o.Authority;
                jwt.Audience = o.Audience;
                jwt.RequireHttpsMetadata = o.RequireHttpsMetadata;
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.ValidateIssuer = true;
                jwt.TokenValidationParameters.ValidateAudience = true;
                jwt.TokenValidationParameters.ValidateLifetime = true;
                jwt.TokenValidationParameters.ClockSkew = TimeSpan.FromMinutes(1);
                jwt.TokenValidationParameters.NameClaimType = "name";
                jwt.TokenValidationParameters.RoleClaimType = Roles.ClaimType;
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Member, p => p.RequireAuthenticatedUser().RequireClaim(Roles.ClaimType, Roles.Adult, Roles.Child))
            .AddPolicy(Policies.Adult, p => p.RequireAuthenticatedUser().RequireClaim(Roles.ClaimType, Roles.Adult))
            // Deny by default (IDN-032): anything not explicitly public needs a household role.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim(Roles.ClaimType, Roles.Adult, Roles.Child).Build());

        return services;
    }

    /// <summary>Foyer's API (<c>/v1</c>), each part's (<c>/mise/v1</c>) and native gRPC: bearer tokens, never a cookie or a redirect.</summary>
    public static bool IsApiRequest(HttpRequest request)
    {
        var pieces = (request.Path.Value ?? "").Split('/', 4);
        return (pieces.Length > 1 && pieces[1] == "v1") || (pieces.Length > 2 && pieces[2] == "v1")
            || (request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
