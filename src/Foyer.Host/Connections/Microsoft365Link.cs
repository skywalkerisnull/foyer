using System.Globalization;
using System.Net;
using System.Text.Json;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Foyer.Host.Connections;

/// <summary>One person's Microsoft 365, read through Microsoft Graph as them. Foyer proves itself with the same certificate as for sign-in.</summary>
internal sealed class Microsoft365Link(IHttpClientFactory clients, ConnectionStore store, AccessTokens tokens, IOptionsMonitor<OpenIdConnectOptions> signIn, IOptions<FoyerAuthOptions> auth,
    IConfiguration configuration, IDataProtectionProvider keys, TimeProvider clock, ILogger<Microsoft365Link> log) : CalendarLink(clients, store, tokens, keys, clock)
{
    public const string Client = "microsoft-365";

    /// <summary>To read, never to change.</summary>
    public const string Scopes = "openid offline_access User.Read Calendars.Read";

    /// <summary>AADSTS9002327: a token for a single-page application is given only to a browser.</summary>
    private const int ForPagesOnly = 9002327;
    private static readonly HashSet<string?> Known = ["invalid_request", "invalid_client", "invalid_grant", "invalid_scope", "unauthorized_client", "unsupported_grant_type", "interaction_required", "consent_required", "login_required", "temporarily_unavailable", "server_error"];
    private readonly AccessTokens tokens = tokens;
    private readonly TimeProvider clock = clock;

    public override string Service => ConnectionStore.Microsoft365;
    public override string Name => "Microsoft 365";
    protected override string Company => "Microsoft";
    protected override string ClientName => Client;
    protected override string Try => "me/calendars?$select=id&$top=1";

    /// <summary>Only where people sign in with Microsoft: it's the same registration.</summary>
    public override Task<bool> IsOfferedAsync(CancellationToken ct) => Task.FromResult(configuration.GetValue<bool?>("Microsoft365:Offered") ?? (Uri.TryCreate(auth.Value.Authority, UriKind.Absolute, out var at) && at.Host == "login.microsoftonline.com"));

    protected override Uri Api => new(configuration["Microsoft365:Graph"] ?? "https://graph.microsoft.com/v1.0/");

    protected override async Task<(string Endpoint, Dictionary<string, string?> Asks)> AuthorizationAsync(CancellationToken ct) =>
        ((await ProviderAsync(ct)).AuthorizationEndpoint, new() { ["client_id"] = auth.Value.ClientId, ["response_mode"] = "query", ["scope"] = Scopes, ["prompt"] = "select_account" });

    protected override void RefreshAsks(Dictionary<string, string> asks) => asks["scope"] = Scopes;

    protected override async Task<string> TokenEndpointAsync(Dictionary<string, string> asks, CancellationToken ct)
    {
        var endpoint = (await ProviderAsync(ct)).TokenEndpoint;
        asks["client_id"] = auth.Value.ClientId;
        if (tokens.Certificate is { } certificate)
        {
            asks["client_assertion_type"] = ClientAssertion.Type;
            asks["client_assertion"] = ClientAssertion.Create(certificate, auth.Value.ClientId, endpoint, clock.GetUtcNow());
        }
        else if (auth.Value.ClientSecret.Length > 0)
        {
            asks["client_secret"] = auth.Value.ClientSecret;
        }

        return endpoint;
    }

    protected override ConnectionException Refused(JsonElement answer, string grant)
    {
        // Taken back, run out, or something they have to do there first (RFC 6749 5.2, OpenID Connect 3.1.2.6).
        var why = Text(answer, "error");
        // Only the number, never the sentence that comes with it, which can name an account.
        var number = answer.TryGetProperty("error_codes", out var codes) && codes.ValueKind == JsonValueKind.Array && codes.GetArrayLength() > 0 && codes[0].ValueKind == JsonValueKind.Number && codes[0].TryGetInt32(out var first) ? first : 0;
        log.LogWarning("Microsoft refused a {Grant}: {Error}, AADSTS{Number}.", grant, Known.Contains(why) ? why : "another error", number);
        var code = number > 0 ? $" Its code is AADSTS{number}." : "";
        return why is "invalid_grant" or "interaction_required" or "consent_required" or "login_required" ? new ConnectionException("Microsoft wants you to agree again." + code, again: true)
            : number == ForPagesOnly ? new ConnectionException("In Entra, Foyer's address for this is listed under \"Single-page application\". Remove it there and add it under \"Web\"." + code)
            : new ConnectionException("Microsoft didn't accept the connection." + code);
    }

    protected override async Task<string> AccountAsync(Given given, Guid person, string subject, CancellationToken ct)
    {
        // Straight from Microsoft over https, so its signature needn't be checked (OpenID Connect 3.1.3.7).
        // On a shared tablet Microsoft offers whoever has signed in there. A calendar is connected by its owner and no one else.
        if (Text(given.Answer, "id_token") is not { } id || new JsonWebToken(id).Subject != subject) throw new ConnectionException("That's another account. Choose the one you sign in to Foyer with.");
        using var me = await ReadAsync(given.Access, "me?$select=displayName,userPrincipalName", ct);
        try
        {
            using var _ = await ReadAsync(given.Access, Try, ct);
        }
        catch (ConnectionException)
        {
            throw new ConnectionException("Foyer couldn't read a calendar in that account.");
        }

        return Said("userPrincipalName") ?? Said("displayName") ?? Name;
        string? Said(string name) => Text(me.RootElement, name) is { Length: > 0 } said ? said : null;
    }

    protected override Task<ConnectionException> WhyAsync(HttpResponseMessage response, bool one, CancellationToken ct) => Task.FromResult(response.StatusCode switch
    {
        HttpStatusCode.Unauthorized => new ConnectionException("Microsoft won't let Foyer see this any more.", again: true),
        HttpStatusCode.Forbidden or HttpStatusCode.NotFound when one => new ConnectionException("Microsoft no longer has it.", onlyThis: true),
        HttpStatusCode.TooManyRequests => new ConnectionException("Microsoft asked Foyer to slow down. It's tried again later.", slow: true),
        _ => NotAsExpected(),
    });

    public override async Task<IReadOnlyList<ListedCalendar>> CalendarsAsync(ConnectionEntity connection, CancellationToken ct)
    {
        var all = new List<(string Id, string Name, bool Main, string? Owner)>();
        foreach (var c in await AllOfAsync(connection, "me/calendars?$select=id,name,isDefaultCalendar,owner&$top=100", false, ct))
        {
            if (Text(c, "id") is { Length: > 0 and <= 500 } id) all.Add((id, Cut(Text(c, "name") ?? "Calendar", 200), Is(c, "isDefaultCalendar"), c.TryGetProperty("owner", out var owner) ? Text(owner, "address") : null));
        }

        // Everyone has a main one: without it this isn't an answer, and nobody's choices go by it.
        if (all.Where(c => c.Main).Take(2).ToList() is not [{ } main]) throw NotAsExpected();
        // Outlook also lists what other people share with them. Those are their owners' to share here, each from their own account.
        return [.. all.Where(c => c.Main || c.Owner is null || main.Owner is null || string.Equals(c.Owner, main.Owner, StringComparison.OrdinalIgnoreCase))
            .Select(c => new ListedCalendar(c.Id, c.Name, c.Main, c.Main || (c.Owner is not null && main.Owner is not null)))];
    }

    public override async Task<List<CalendarEventEntity>> EventsAsync(ConnectionEntity connection, CalendarEntity calendar, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var details = calendar.Sharing == CalendarEntity.Full ? ",subject,location,sensitivity" : "";
        var path = $"me/calendars/{Uri.EscapeDataString(calendar.SourceId)}/calendarView?startDateTime={Day(from)}&endDateTime={Day(to)}&$select=start,end,isAllDay,showAs,isCancelled{details}&$top=200";
        return [.. (await AllOfAsync(connection, path, true, ct)).Select(e => Read(e, calendar)).OfType<CalendarEventEntity>()];
        static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'00:00:00'Z'", CultureInfo.InvariantCulture);
    }

    private Task<List<JsonElement>> AllOfAsync(ConnectionEntity connection, string path, bool one, CancellationToken ct) =>
        AllAsync(connection, path, "value", answer => Text(answer, "@odata.nextLink") is { } link ? PathOf(link) ?? throw NotAsExpected() : null, one, ct);

    internal static CalendarEventEntity? Read(JsonElement e, CalendarEntity calendar)
    {
        if (Is(e, "isCancelled") || When(e, "start") is not { } start || When(e, "end") is not { } end || end < start) return null;
        // Marked private, personal or confidential, or not said: only that they're busy.
        var full = calendar.Sharing == CalendarEntity.Full && Text(e, "sensitivity") == "normal";
        // Something they're free for, like a birthday, says nothing when all it can say is "busy".
        if (!full && (Text(e, "showAs") is "free" or "workingElsewhere")) return null;
        return new()
        {
            Id = Guid.CreateVersion7(), CalendarId = calendar.Id, StartsAt = start, EndsAt = end, AllDay = Is(e, "isAllDay"),
            Title = full ? Cut(Text(e, "subject") is { Length: > 0 } said ? said : "No title", 300) : null,
            Place = full && e.TryGetProperty("location", out var where) && Text(where, "displayName") is { Length: > 0 } place ? Cut(place, 300) : null,
        };
    }

    /// <summary>Graph gives times in UTC unless asked otherwise, without saying so in the time itself.</summary>
    private static DateTimeOffset? When(JsonElement e, string name) =>
        e.TryGetProperty(name, out var at) && Text(at, "timeZone") == "UTC" && DateTimeOffset.TryParse(Text(at, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) ? when : null;

    private async Task<Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration> ProviderAsync(CancellationToken ct)
    {
        try
        {
            return await signIn.Get(OpenIdConnectDefaults.AuthenticationScheme).ConfigurationManager!.GetConfigurationAsync(ct);
        }
        catch (InvalidOperationException)
        {
            throw new ConnectionException("Microsoft isn't answering just now.");
        }
    }
}
