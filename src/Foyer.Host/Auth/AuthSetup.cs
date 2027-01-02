using System.Security.Claims;
using Foyer.Host.Accounts;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;

namespace Foyer.Host.Auth;

internal static class AuthSetup
{
    public const string Smart = "smart";
    /// <summary>Not "foyer.auth", as it was until sessions were kept: a version from then would go by one of these for a month without asking the provider. A browser takes "__Host-" only from this address itself, by https.</summary>
    public const string SessionCookie = "__Host-foyer.session";
    private const string TriedCookie = "foyer.tried";

    /// <summary>
    /// Browsers sign in with OIDC authorization code + PKCE into a cookie; the API takes bearer tokens only
    /// (IDN-022). One policy scheme picks between them so the API never answers with a login redirect.
    /// </summary>
    public static IServiceCollection AddFoyerAuth(this IServiceCollection services, IConfiguration configuration, IEnumerable<Permission> permissions)
    {
        var section = configuration.GetSection(FoyerAuthOptions.Section);
        services.Configure<FoyerAuthOptions>(section);
        services.PostConfigure<FoyerAuthOptions>(s => s.Settle(configuration));
        var (o, own) = (FoyerAuthOptions.From(configuration), FoyerAuthOptions.IsOwnProvider(configuration));
        if (string.IsNullOrWhiteSpace(o.Authority))
        {
            throw new InvalidOperationException("Auth:Authority is not configured. Foyer has no anonymous mode.");
        }

        // A certificate, not a secret, proves who Foyer is at the code exchange. One that can't be used stops the start.
        var certificate = ClientAssertion.Of(o);

        services.AddSingleton<PlaceHere>();
        services.AddSingleton<KeptSignIns>().AddSingleton<EndedSessions>();
        if (own) services.AddOwnProviderClient(configuration);

        services.AddAuthentication(a =>
            {
                a.DefaultScheme = Smart;
                a.DefaultChallengeScheme = Smart;
            })
            .AddPolicyScheme(Smart, "Cookie or bearer", p => p.ForwardDefaultSelector = context =>
                IsApiRequest(context.Request) || (ComeBack.IsFragment(context.Request.Path) && context.Request.Headers.Authorization.Count > 0) || (IsHubRequest(context.Request) && context.Request.Headers.Authorization.Count > 0)
                    ? JwtBearerDefaults.AuthenticationScheme
                    : CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, c =>
            {
                c.Cookie.Name = SessionCookie;
                c.Cookie.HttpOnly = true;
                c.Cookie.Path = "/";
                c.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                c.Cookie.SameSite = SameSiteMode.Lax;
                // KeptSignIns says how long it lasts, and asks the provider again meanwhile.
                c.SlidingExpiration = false;
                c.AccessDeniedPath = "/denied";
                c.Events.OnSigningIn = context => context.HttpContext.RequestServices.GetRequiredService<KeptSignIns>().BeginAsync(context);
                c.Events.OnValidatePrincipal = context => context.HttpContext.RequestServices.GetRequiredService<KeptSignIns>().CheckAsync(context);
                c.Events.OnSigningOut = context => context.HttpContext.RequestServices.GetRequiredService<KeptSignIns>().EndAsync(context);
                c.Events.OnRedirectToAccessDenied = context =>
                {
                    // A page put into a piece of a page would ask for that piece again, for ever.
                    if (ComeBack.WantsNoPage(context.Request) || IsHubRequest(context.Request)) context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    else context.Response.Redirect(context.RedirectUri);
                    return Task.CompletedTask;
                };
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
                // Link the sign-in to its person as it arrives (Home/SignInRules).
                oidc.Events.OnTokenValidated = context =>
                {
                    // No role means every page is refused: say which values came, never the token or who it was (IDN-051).
                    if (context.HttpContext.RequestServices.GetRequiredService<PlaceHere>().Said(context.Principal!) == TokenSays.Nobody)
                    {
                        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthSetup))
                            .LogWarning("A sign-in has no household role: its {RoleClaimType} claim held [{Values}], and Auth:RoleMap grants a role for none of them.",
                                o.RoleClaimType, string.Join(", ", context.Principal!.FindAll(o.RoleClaimType).Select(c => c.Value).Distinct(StringComparer.Ordinal)));
                    }

                    return Home.PersonDirectory.ClaimOnSignInAsync(context);
                };
                if (certificate is not null)
                {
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
                if (own)
                {
                    oidc.Events.OnAuthorizationCodeReceived = context =>
                    {
                        context.TokenEndpointRequest!.ClientSecret = context.HttpContext.RequestServices.GetRequiredService<FoyerItself>().Word();
                        return Task.CompletedTask;
                    };
                    oidc.Events.OnTokenResponseReceived = context => context.HttpContext.RequestServices.GetRequiredService<OwnProvider>().KnowAsync(context.TokenEndpointResponse.IdToken, context.HttpContext.RequestAborted);
                    // Signed out of Foyer is signed out of the account in this browser too. It's the same Foyer, so nobody is sent anywhere for it, and there's no address that signs people out.
                    oidc.Events.OnRedirectToIdentityProviderForSignOut = async context =>
                    {
                        if (context.HttpContext.RequestServices.GetService<AccountSessions>() is { } sessions)
                        {
                            if (AccountSessions.Id(context.HttpContext.User) is { } session) await sessions.EndAsync(session, CancellationToken.None);
                            await sessions.EndAsync(context.HttpContext, CancellationToken.None);
                        }

                        context.Response.Redirect(context.Properties.RedirectUri ?? "/");
                        context.HandleResponse();
                    };
                }

                // A page being swapped in can't follow a redirect to another site: tell htmx to go there as a page.
                oidc.Events.OnRedirectToIdentityProvider = async context =>
                {
                    // A live connection is no page: signed out, it's told so rather than sent to sign in.
                    if (IsHubRequest(context.Request))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.HandleResponse();
                        return;
                    }

                    // They're signed in, and asked whether it's still them: it says itself where they go afterwards.
                    if (context.Properties.Items.Remove(AskingAgain.Item, out var what))
                    {
                        (context.ProtocolMessage.Prompt, context.ProtocolMessage.Parameters[AskingAgain.About]) = (OpenIdConnectPrompt.Login, what);
                        if (await KeptSignIns.OfflineAsync(context.Options, context.HttpContext.RequestAborted) is { } also) context.ProtocolMessage.Scope += " " + also;
                        return;
                    }

                    var back = ComeBack.AfterSignIn(context.HttpContext);
                    context.Properties.RedirectUri = back;
                    if (context.Request.Headers.ContainsKey("HX-Request"))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.Headers["HX-Redirect"] = back;
                        // The answer is that header: no error page in its place.
                        if (context.HttpContext.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
                        context.HandleResponse();
                        return;
                    }

                    // What lets Foyer ask again, later, whether they may still be signed in. Some providers give it unasked, and refuse to be asked.
                    if (await KeptSignIns.OfflineAsync(context.Options, context.HttpContext.RequestAborted) is { } offline) context.ProtocolMessage.Scope += " " + offline;
                };
                // Come back to in another browser, or after too long, a sign-in can't be finished. The provider knows them by now, so trying
                // again usually goes through without a word. Once: after that it's theirs to ask for.
                oidc.Events.OnRemoteFailure = context =>
                {
                    context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthSetup)).LogWarning("A sign-in didn't finish.");
                    Unfinished(context.HttpContext);
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
                // The provider knows them and won't let them in. Asking it again would go round and round.
                oidc.Events.OnAccessDenied = context =>
                {
                    context.Response.Redirect("/denied");
                    context.HandleResponse();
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
                // With Entra ID a sign-in's own token (the id token) names the same audience. Only one with Foyer's scope is for the API.
                var scopes = o.Scopes.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
                // An assistant learns where to sign in from its 401 (RFC 9728).
                jwt.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context => own ? context.HttpContext.RequestServices.GetRequiredService<OwnProvider>().KnowAsync(Sent(context.Request), context.HttpContext.RequestAborted) : Task.CompletedTask,
                    OnTokenValidated = async context =>
                    {
                        if (await context.HttpContext.RequestServices.GetRequiredService<EndedSessions>().HasAsync(context.Principal, context.HttpContext.RequestAborted)) context.Fail("The session it was given under has ended.");
                        // An assistant's: good at /mcp, and beyond it only for the call its tool was allowed (ADR-0006).
                        else if (ApiScope.ClientOf(context.Principal!) is { } client && o.Assistants.Keys.FirstOrDefault(k => k.Equals(client, StringComparison.OrdinalIgnoreCase)) is { } assistant)
                        {
                            if (!context.HttpContext.RequestServices.GetRequiredService<ISettings>().Get(Home.HomeSettings.Assistants)) context.Fail("Assistants are turned off.");
                            else if (string.IsNullOrWhiteSpace(o.AssistantScope) || !ApiScope.IsMet(context.Principal!, [o.AssistantScope])) context.Fail("The token isn't one for assistants.");
                            else if (!IsMcpRequest(context.Request) && !context.HttpContext.RequestServices.GetRequiredService<Assistants.AssistantProof>().Covers(context.HttpContext)) context.Fail("An assistant can only use its tools.");
                            else ((ClaimsIdentity)context.Principal!.Identity!).AddClaim(new Claim(Roles.AssistantClaim, assistant));
                        }
                        else if (scopes.Length > 0 && !ApiScope.IsFrom(context.Principal!, o.ApiClients.Length > 0 ? o.ApiClients : [o.ClientId])) context.Fail("The token was given to a program that isn't one of Foyer's.");
                        else if (!ApiScope.IsMet(context.Principal!, scopes)) context.Fail("The token isn't for the API: it has none of Foyer's scopes.");
                        // Lumen's tools use the person's own token, and are held to the methods they name all the same (ADR-0011).
                        else if (context.Request.Headers.ContainsKey(AssistantCall.Header) && !context.HttpContext.RequestServices.GetRequiredService<Assistants.AssistantProof>().Covers(context.HttpContext)) context.Fail("The call isn't one its tool said it makes.");
                    },
                    OnChallenge = async context =>
                    {
                        if (!IsMcpRequest(context.Request)) return;
                        context.HandleResponse();
                        await context.HttpContext.ChallengeAsync(McpAuthenticationDefaults.AuthenticationScheme);
                    },
                };
            })
            .AddMcp(mcp =>
            {
                mcp.ResourceMetadata = new ProtectedResourceMetadata
                {
                    // The same provider as the pages. The address it's for is worked out from the request.
                    AuthorizationServers = { o.Authority }, ScopesSupported = { "openid", "profile" }, ResourceName = "Foyer",
                };
                // The assistants' own scope: Foyer's ordinary one gets them nowhere.
                if (!string.IsNullOrWhiteSpace(o.AssistantScope)) mcp.ResourceMetadata.ScopesSupported.Add(o.AssistantScope.Trim());
            });

        if (own)
        {
            services.AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme).Configure<OwnProvider, IHttpClientFactory>((oidc, provider, clients) =>
                (oidc.ConfigurationManager, oidc.Backchannel) = (provider, clients.CreateClient(ToTheProvider.Client)));
            services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<OwnProvider>((jwt, provider) => jwt.ConfigurationManager = provider);
        }

        services.AddScoped<IAuthorizationHandler, ConfirmedAdultHandler>();
        services.AddSingleton<Freshness>().AddSingleton<IAuthorizationHandler, FreshHandler>().AddSingleton<IAuthorizationMiddlewareResultHandler, FreshAnswers>().AddSingleton<KeptForms>();
        var policies = services.AddAuthorizationBuilder();
        foreach (var id in permissions.Select(p => p.Id)) policies.AddPolicy(id, p => p.RequireAuthenticatedUser().RequireAssertion(c => c.User.IsMember() && c.User.May(id)));
        policies
            .AddPolicy(Policies.Member, p => p.RequireAuthenticatedUser().RequireClaim(Roles.ClaimType, Roles.Adult, Roles.Child))
            .AddPolicy(Assistants.McpSetup.Policy, p => p.RequireAuthenticatedUser().RequireAssertion(c => c.User.IsMember() && c.User.IsAssistant()))
            .AddPolicy(Policies.Adult, p => p.RequireAuthenticatedUser().RequireClaim(Roles.ClaimType, Roles.Adult).AddRequirements(new ConfirmedAdult()))
            .AddPolicy(Policies.RunsFoyer, p => p.RequireAuthenticatedUser().AddRequirements(new FreshRequirement(FreshFor.Running)).RequireAssertion(c => ServersOwn.Names(configuration, RunsFoyer.Key, c.User)))
            // Deny by default (IDN-032): anything not explicitly public needs a household role.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim(Roles.ClaimType, Roles.Adult, Roles.Child).Build());

        return services;
    }

    /// <summary>The token a request came with.</summary>
    private static string? Sent(HttpRequest request) =>
        System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var sent) && sent.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ? sent.Parameter : null;

    /// <summary>A part's notify-only hubs: pages connect with their session, other clients with a token.</summary>
    public static bool IsHubRequest(HttpRequest request) => IsUnderPart(request, "hubs");

    /// <summary>For a sign-in that can't be finished: once more by itself, and after that when they ask.</summary>
    public static void Unfinished(HttpContext context)
    {
        var tried = context.Request.Cookies.ContainsKey(TriedCookie);
        if (tried) context.Response.Cookies.Delete(TriedCookie);
        else context.Response.Cookies.Append(TriedCookie, "1", new CookieOptions { MaxAge = TimeSpan.FromMinutes(1), HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax });
        context.Response.Redirect(tried ? "/denied?unfinished=1" : "/");
    }

    /// <summary>The server for assistants: tokens only, like the API it calls.</summary>
    public static bool IsMcpRequest(HttpRequest request) => request.Path.StartsWithSegments(Assistants.McpSetup.Path);

    private static bool IsUnderPart(HttpRequest request, string name) =>
        (request.Path.Value ?? "").Split('/', 4) is [_, _, var second, ..] && second.Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Foyer's API (<c>/v1</c>), each part's (<c>/mise/v1</c>) and native gRPC: bearer tokens, never a cookie or a redirect.</summary>
    public static bool IsApiRequest(HttpRequest request)
    {
        var pieces = (request.Path.Value ?? "").Split('/', 4);
        return (pieces.Length > 1 && IsV1(pieces[1])) || (pieces.Length > 2 && IsV1(pieces[2])) || IsMcpRequest(request)
            || (request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) ?? false);

        // As routing reads it.
        static bool IsV1(string piece) => piece.Equals("v1", StringComparison.OrdinalIgnoreCase);
    }
}
