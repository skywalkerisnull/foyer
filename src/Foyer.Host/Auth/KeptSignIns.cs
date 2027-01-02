using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Npgsql;

namespace Foyer.Host.Auth;

/// <summary>
/// Keeps somebody signed in on a browser for as long as <see cref="ServerSettings.SignedInIdle"/> and <see cref="ServerSettings.SignedInMost"/> say (ADR-0020). The provider is still asked about every
/// hour whether they may, and who they are: one it has shut out is out by then, and a role that was taken away is gone. What it's asked with, the refresh token, stays in <c>home.kept_sign_ins</c>;
/// the browser has only the row's id and the tokens of the hour. Signing out deletes the row.
/// </summary>
internal sealed class KeptSignIns(IDataProtectionProvider keys, ISettings settings, IOptionsMonitor<OpenIdConnectOptions> oidc, AccessTokens credentials,
    IOptions<FoyerAuthOptions> auth, PlaceHere place, Homes homes, IServiceScopeFactory scopes, LivePages live, TimeProvider clock, ILogger<KeptSignIns> log)
{
    private const string IdItem = "foyer.kept", AskItem = "foyer.kept.ask", GoodItem = "foyer.kept.good", SwitchItem = "foyer.switching", RenewedItem = "foyer.renewed";

    /// <summary>In a browser that has just signed out: which session that was. An answer still on its way may bring that session's cookie back.</summary>
    private const string OutCookie = "foyer.out";

    /// <summary>How long the provider has to answer. People are waiting for a page.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>After it didn't, it's left alone for this long while what it last said still holds.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);

    private readonly IDataProtector protector = keys.CreateProtector("foyer.kept-sign-ins.v1");
    private readonly ConcurrentDictionary<Guid, Lazy<Task<Answer>>> asking = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> pausedUntil = new();

    private sealed record Tokens(string Refresh, string Id, string Access, DateTimeOffset AccessEnds);
    /// <param name="Who">Null when there's nothing new: it has ended, or the provider couldn't be asked.</param>
    private sealed record Answer(bool Ended, ClaimsIdentity? Who = null, Tokens? Tokens = null, DateTimeOffset AskAt = default, DateTimeOffset GoodUntil = default, DateTimeOffset EndsAt = default);

    /// <summary>As a browser is given its cookie. Without a refresh token, or with staying signed in turned off, the session ends when the sign-in's token does.</summary>
    public async Task BeginAsync(CookieSigningInContext context)
    {
        // Its row is written already, and its times are the old session's.
        if (context.HttpContext.Items.ContainsKey(SwitchItem)) return;
        var (session, now) = (context.Properties, clock.GetUtcNow());
        var tokens = session.GetTokens().ToList();
        var refresh = tokens.Find(t => t.Name == "refresh_token")?.Value;
        // It never goes to the browser, kept or not.
        session.StoreTokens(tokens.Where(t => t.Name != "refresh_token"));
        var latest = now + auth.Value.LongestSession;
        var tokenEnds = session.ExpiresUtc is { } ends && ends < latest ? ends : latest;
        session.ExpiresUtc = tokenEnds;
        // With several homes even one that ends with its token has a row, as switching has to end it.
        var kept = refresh is { Length: > 0 } && Idle > TimeSpan.Zero;
        if ((!kept && homes.OnlyOne) || context.Principal is null || place.Said(context.Principal) == TokenSays.Nobody || context.Principal.FindFirst("sub")?.Value is not { } subject) return;
        if (session.GetTokenValue("id_token") is not { } id || session.GetTokenValue("access_token") is not { } access) return;

        var accessEnds = DateTimeOffset.TryParse(session.GetTokenValue("expires_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var said) ? said : tokenEnds;
        var (askAt, goodUntil) = kept ? Times(now, tokenEnds, accessEnds) : (tokenEnds, tokenEnds);
        var (key, until) = (Guid.CreateVersion7(), kept ? EndsAt(now, now) : tokenEnds);
        // The session this browser had until now has no cookie to end it by any more.
        var before = context.Options.CookieManager.GetRequestCookie(context.HttpContext, context.Options.Cookie.Name!) is { } old && context.Options.TicketDataFormat.Unprotect(old)?.Properties is { } was ? IdOf(was) : Guid.Empty;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            await db.KeptSignIns.Where(s => s.EndsAt <= now || s.Id == before).ExecuteDeleteAsync(CancellationToken.None);
            await db.BulkInsertAsync([new KeptSignInEntity { Id = key, Subject = subject, Tokens = Close(new(kept ? refresh! : "", id, access, accessEnds)), AskAt = askAt, GoodUntil = goodUntil, StartedAt = now, UsedAt = now, EndsAt = until }], CancellationToken.None);
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException)
        {
            log.LogWarning(e, "A sign-in couldn't be kept, so it ends with its token.");
            return;
        }

        Write(session, key, now, askAt, goodUntil, until);
    }

    /// <summary>On every request with a cookie. Nearly always the hour isn't over, and nothing is asked of anyone.</summary>
    public async Task CheckAsync(CookieValidatePrincipalContext context)
    {
        var (session, now) = (context.Properties, clock.GetUtcNow());
        // One of the shorter kind ends by itself. Where there are several homes there's none of those but from before there were: switching couldn't end it, so they sign in again.
        if (!session.Items.TryGetValue(IdItem, out var said))
        {
            if (!homes.OnlyOne) context.RejectPrincipal();
            return;
        }

        if (!Guid.TryParse(said, out var key) || !Read(session, AskItem, out var askAt) || !Read(session, GoodItem, out var goodUntil) || context.Principal?.FindFirst("sub")?.Value is not { } subject)
        {
            context.RejectPrincipal();
            return;
        }

        if (context.Request.Cookies[OutCookie] == key.ToString())
        {
            context.RejectPrincipal();
            return;
        }

        context.HttpContext.Items[IdItem] = key;
        // A copy of a cookie that was switched away from is good for nothing, at once.
        if (!homes.OnlyOne && !await IsThereAsync(key, context.HttpContext.RequestAborted))
        {
            context.RejectPrincipal();
            return;
        }

        // Whoever wants out is let out, whatever the provider would say, and whether or not it can.
        if (now < askAt || (HttpMethods.IsPost(context.Request.Method) && context.Request.Path == "/signout")) return;
        var answer = await OnceAsync(key, subject);
        if (answer is { Who: { } who, Tokens: { } tokens })
        {
            // Each request has its own.
            context.ReplacePrincipal(new ClaimsPrincipal(who.Clone()));
            session.UpdateTokenValue("id_token", tokens.Id);
            session.UpdateTokenValue("access_token", tokens.Access);
            session.UpdateTokenValue("expires_at", tokens.AccessEnds.ToString("o", CultureInfo.InvariantCulture));
            Write(session, key, now, answer.AskAt, answer.GoodUntil, answer.EndsAt);
            context.ShouldRenew = true;
            if (!homes.OnlyOne) NeverLate(context.HttpContext, key);
        }
        else if (answer.Ended || now >= goodUntil)
        {
            context.RejectPrincipal();
        }
    }

    /// <summary>
    /// The same person goes to another of their homes (ADR-0028, section 1): a new session and a new cookie for it, and the old one is over. Only this browser's. It lasts as long as the old one would
    /// have. Whether they're in that home is for whoever calls this.
    /// </summary>
    /// <returns>False when there was no session to go from.</returns>
    public async Task<bool> SwitchAsync(HttpContext http, Guid home)
    {
        var was = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (was is not { Succeeded: true, Principal: { } who, Properties: { } session } || IdOf(session) is var old && old == Guid.Empty) return false;
        var key = Guid.CreateVersion7();
        DateTimeOffset askAt, goodUntil, ends;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
            // Held, as a renewal holds it: what it was given to ask the provider with is good once, so the two can't both have it.
            if (await db.KeptSignIns.AsNoTracking().Where(s => s.Id == old).ForUpdate().FirstOrDefaultAsync(CancellationToken.None) is not { } row) return false;
            (askAt, goodUntil, ends) = (row.AskAt, row.GoodUntil, row.EndsAt);
            row.Id = key;
            await db.BulkInsertAsync([row], CancellationToken.None);
            await db.KeptSignIns.Where(s => s.Id == old).ExecuteDeleteAsync(CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
        }

        AccountHomes.Write(session, home);
        Write(session, key, clock.GetUtcNow(), askAt, goodUntil, ends);
        http.Items[SwitchItem] = true;
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, who, session);
        Out(http, old);
        AccountHomes.Remember(http, home);
        live.Close(p => p.Session == old);
        return true;
    }

    private async Task<bool> IsThereAsync(Guid key, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HomeDbContext>().KeptSignIns.AnyAsync(s => s.Id == key, ct);
    }

    /// <summary>
    /// An answer that renews the session's cookie, and took so long that they've switched meanwhile, leaves the cookie out: it would put the old home's, which is over, in the new one's place.
    /// What's asked for as an answer starts is done last in, first out, and the cookie's own is there already: this has to be asked for before it (<see cref="BeforeCookies"/>).
    /// </summary>
    private static void NeverLate(HttpContext http, Guid key) => http.Items[RenewedItem] = key;

    /// <summary>Goes before signing in is read, where there are several homes.</summary>
    public void BeforeCookies(HttpContext http) => http.Response.OnStarting(async () =>
    {
        if (!http.Items.TryGetValue(RenewedItem, out var renewed) || renewed is not Guid key || http.Items.ContainsKey(SwitchItem) || await IsThereAsync(key, CancellationToken.None)) return;
        var cookies = http.Response.Headers.SetCookie;
        http.Response.Headers.SetCookie = cookies.Where(c => c?.StartsWith(AuthSetup.SessionCookie, StringComparison.Ordinal) != true).ToArray();
    });

    /// <summary>For as long as a cookie that comes back would be gone by without a look at its row.</summary>
    private void Out(HttpContext http, Guid key) =>
        http.Response.Cookies.Append(OutCookie, key.ToString(), new CookieOptions { MaxAge = auth.Value.AskedAgainAfter + TimeSpan.FromMinutes(1), HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax });

    /// <summary>Somebody signs out: this browser's cookie is good for nothing once its hour is over, whoever has a copy.</summary>
    public async Task EndAsync(CookieSigningOutContext context)
    {
        var session = (await context.HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme)).Properties;
        if (session is null || IdOf(session) is var key && key == Guid.Empty) return;
        Out(context.HttpContext, key);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HomeDbContext>().KeptSignIns.Where(s => s.Id == key).ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException)
        {
            log.LogWarning(e, "A kept sign-in couldn't be deleted as somebody signed out.");
        }
    }

    /// <summary>The scope a refresh token is given for, when the provider says it knows it. Entra ID gives a new one at a renewal only if it's asked for there too.</summary>
    public static async Task<string?> OfflineAsync(OpenIdConnectOptions options, CancellationToken ct) =>
        (await options.ConfigurationManager!.GetConfigurationAsync(ct)).ScopesSupported.Contains(OpenIdConnectScope.OfflineAccess) && !options.Scope.Contains(OpenIdConnectScope.OfflineAccess) ? OpenIdConnectScope.OfflineAccess : null;

    private static Guid IdOf(AuthenticationProperties session) => session.Items.TryGetValue(IdItem, out var said) && Guid.TryParse(said, out var key) ? key : Guid.Empty;

    /// <summary>Which session a request's cookie is of, when it's one that's kept.</summary>
    /// <remarks>Looked for, as a live connection that asks over and over has a copy of its request, and that copy fails for what isn't there.</remarks>
    internal static Guid? SessionOf(HttpContext? http) => http is not null && http.Items.TryGetValue(IdItem, out var key) ? key as Guid? : null;

    private TimeSpan Idle => TimeSpan.FromDays(settings.Get(ServerSettings.SignedInIdle));

    private DateTimeOffset EndsAt(DateTimeOffset started, DateTimeOffset used)
    {
        var (idle, most) = (used + Idle, started + TimeSpan.FromDays(settings.Get(ServerSettings.SignedInMost)));
        return idle < most ? idle : most;
    }

    /// <summary>A little before the tokens end, so that no page is left with one that ends as it's used.</summary>
    private (DateTimeOffset AskAt, DateTimeOffset GoodUntil) Times(DateTimeOffset now, DateTimeOffset idEnds, DateTimeOffset accessEnds)
    {
        var good = new[] { idEnds, accessEnds, now + auth.Value.AskedAgainAfter }.Min();
        var early = (good - now) / 4;
        return (good - (early < TimeSpan.FromMinutes(5) ? early : TimeSpan.FromMinutes(5)), good);
    }

    private static void Write(AuthenticationProperties session, Guid key, DateTimeOffset now, DateTimeOffset askAt, DateTimeOffset goodUntil, DateTimeOffset ends)
    {
        session.Items[IdItem] = key.ToString();
        session.Items[AskItem] = askAt.ToString("o", CultureInfo.InvariantCulture);
        session.Items[GoodItem] = goodUntil.ToString("o", CultureInfo.InvariantCulture);
        // Both: a renewed cookie lasts as long again as is between them. And for the browser to keep it when it's closed, as a phone does with an app.
        (session.IssuedUtc, session.ExpiresUtc, session.IsPersistent) = (now, ends, true);
    }

    private static bool Read(AuthenticationProperties session, string item, out DateTimeOffset at) =>
        DateTimeOffset.TryParse(session.Items.TryGetValue(item, out var said) ? said : null, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out at);

    /// <summary>A page asks for many things at once, all with the one old cookie: they share one question. Between containers, the row's lock sees to it.</summary>
    private async Task<Answer> OnceAsync(Guid key, string subject)
    {
        if (pausedUntil.TryGetValue(key, out var until))
        {
            if (clock.GetUtcNow() < until) return new(Ended: false);
            pausedUntil.TryRemove(key, out _);
        }

        var mine = new Lazy<Task<Answer>>(() => AskAsync(key, subject));
        var shared = asking.GetOrAdd(key, mine);
        try
        {
            return await shared.Value;
        }
        finally
        {
            if (ReferenceEquals(shared, mine)) asking.TryRemove(key, out _);
        }
    }

    private async Task<Answer> AskAsync(Guid key, string subject)
    {
        // Not the request's: others wait for the same answer. A new refresh token that's been given must be written down.
        using var limit = new CancellationTokenSource(Wait, clock);
        try
        {
            return await RenewAsync(key, subject, limit.Token);
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException or HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            log.LogWarning("Whether somebody may stay signed in couldn't be asked: {Kind}.", e.GetType().Name);
            pausedUntil[key] = clock.GetUtcNow() + Pause;
            return new(Ended: false);
        }
    }

    private async Task<Answer> RenewAsync(Guid key, string subject, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Held while the provider is asked: a refresh token is good for one question.
        var row = await db.KeptSignIns.AsNoTracking().Where(s => s.Id == key && s.Subject == subject).ForUpdate().FirstOrDefaultAsync(ct);
        // Signed out, here or in a copy of this browser.
        if (row is null) return new(Ended: true);
        var (askAt, goodUntil, started, used) = (row.AskAt, row.GoodUntil, row.StartedAt, row.UsedAt);
        var now = clock.GetUtcNow();
        // By what's set now, which may be less than when it began.
        if (EndsAt(started, used) <= now || Open(row.Tokens) is not { } kept) return await EndedAsync();

        // Another container has asked already.
        if (now < askAt) return await IdentityAsync(kept.Id, subject, ct) is { } same ? new(false, same, kept, askAt, goodUntil, EndsAt(started, used)) : await EndedAsync();

        // It was to end with its token.
        if (kept.Refresh.Length == 0) return await EndedAsync();
        var (next, refused) = await FromProviderAsync(kept, now, ct);
        if (refused) return await EndedAsync();
        if (next is null || await IdentityAsync(next.Id, subject, ct) is not { } who) return await EndedAsync();
        (askAt, goodUntil) = Times(now, new DateTimeOffset(new JsonWebToken(next.Id).ValidTo, TimeSpan.Zero), next.AccessEnds);
        var (ends, tokens) = (EndsAt(started, now), Close(next));
        await db.KeptSignIns.Where(s => s.Id == key).ExecuteUpdateAsync(s => s.SetProperty(x => x.Tokens, tokens).SetProperty(x => x.AskAt, askAt).SetProperty(x => x.GoodUntil, goodUntil)
            .SetProperty(x => x.UsedAt, now).SetProperty(x => x.EndsAt, ends), CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        // As at a sign-in: what a changed role takes away is taken away.
        await using (var after = scopes.CreateAsyncScope()) await PersonDirectory.ClaimAsync(after.ServiceProvider, new ClaimsPrincipal(who), false, CancellationToken.None);
        return new(false, who, next, askAt, goodUntil, ends);

        async Task<Answer> EndedAsync()
        {
            await db.KeptSignIns.Where(s => s.Id == key).ExecuteDeleteAsync(CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
            return new(Ended: true);
        }
    }

    /// <summary>New tokens; or that it refused, for good. Anything else it says or doesn't say is thrown, and tried again later.</summary>
    private async Task<(Tokens? Next, bool Refused)> FromProviderAsync(Tokens kept, DateTimeOffset now, CancellationToken ct)
    {
        var options = oidc.Get(OpenIdConnectDefaults.AuthenticationScheme);
        var endpoint = (await options.ConfigurationManager!.GetConfigurationAsync(ct)).TokenEndpoint;
        var asks = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = kept.Refresh, ["client_id"] = options.ClientId!, ["scope"] = string.Join(' ', [.. options.Scope, .. await OfflineAsync(options, ct) is { } offline ? (string[])[offline] : []]) };
        if (credentials.Certificate is { } certificate)
        {
            asks["client_assertion_type"] = ClientAssertion.Type;
            asks["client_assertion"] = ClientAssertion.Create(certificate, options.ClientId!, endpoint, now);
        }
        else if (options.ClientSecret is { Length: > 0 } secret)
        {
            asks["client_secret"] = secret;
        }

        using var response = await options.Backchannel.PostAsync(endpoint, new FormUrlEncodedContent(asks), ct);
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var said = answer.RootElement;
        if (!response.IsSuccessStatusCode)
        {
            // Taken back, run out, or something they have to do there first (RFC 6749 5.2, OpenID Connect 3.1.2.6).
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized && Text(said, "error") is "invalid_grant" or "interaction_required" or "consent_required" or "login_required") return (null, true);
            throw new HttpRequestException("The sign-in provider didn't renew a sign-in.", null, response.StatusCode);
        }

        // Without the token that says who they are, their role can't be known: they sign in again.
        if (Text(said, "access_token") is not { } access || Text(said, "id_token") is not { } id) return (null, false);
        var lasts = said.TryGetProperty("expires_in", out var seconds) && seconds.ValueKind == JsonValueKind.Number && seconds.TryGetInt32(out var n) ? n : 300;
        // Most give a new one each time, and the old one runs out.
        return (new(Text(said, "refresh_token") ?? kept.Refresh, id, access, now.AddSeconds(lasts)), false);
    }

    /// <summary>Who a token names, as signing in with it would have it. Null when it's somebody else. One that isn't the provider's, or isn't for Foyer, is thrown.</summary>
    private async Task<ClaimsIdentity?> IdentityAsync(string token, string subject, CancellationToken ct)
    {
        var options = oidc.Get(OpenIdConnectDefaults.AuthenticationScheme);
        var provider = await options.ConfigurationManager!.GetConfigurationAsync(ct);
        var rules = options.TokenValidationParameters.Clone();
        (rules.ValidIssuer, rules.IssuerSigningKeys) = (provider.Issuer, provider.SigningKeys);
        var read = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(token, rules);
        if (!read.IsValid)
        {
            // The provider may have changed its keys: they're fetched before it's asked again.
            options.ConfigurationManager.RequestRefresh();
            throw new InvalidOperationException("The sign-in provider's token wasn't accepted.", read.Exception);
        }

        if (read.ClaimsIdentity.FindFirst("sub")?.Value != subject) return null;
        using var nothing = JsonDocument.Parse("{}");
        foreach (var action in options.ClaimActions) action.Run(nothing.RootElement, read.ClaimsIdentity, options.ClaimsIssuer ?? OpenIdConnectDefaults.AuthenticationScheme);
        return read.ClaimsIdentity;
    }

    private string Close(Tokens tokens) => protector.Protect(JsonSerializer.Serialize(tokens));

    /// <summary>Null when Foyer's keys are no longer those it was closed with.</summary>
    private Tokens? Open(string closed)
    {
        try
        {
            return JsonSerializer.Deserialize<Tokens>(protector.Unprotect(closed));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var said) && said.ValueKind == JsonValueKind.String && said.GetString() is { Length: > 0 } text ? text : null;
}
