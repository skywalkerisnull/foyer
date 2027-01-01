using System.Globalization;
using System.Net;
using System.Text.Json;
using Foyer.Host.Data;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.Host.Connections;

/// <summary>
/// One person's Google Calendar, read as them. Whoever runs Foyer gives it a client ID and secret of their own at Google (docs/getting-started.md). The calendars' ids are their
/// owners' addresses, so what's asked is never traced.
/// </summary>
internal sealed class GoogleLink(IHttpClientFactory clients, ConnectionStore store, AccessTokens tokens, IConfiguration configuration, IDataProtectionProvider keys, TimeProvider clock, ILogger<GoogleLink> log)
    : CalendarLink(clients, store, tokens, keys, clock)
{
    public const string Client = "google-calendar";

    /// <summary>To see which calendars they have, and what's on in those that are theirs. Nothing about them besides, and nothing that changes anything.</summary>
    public const string ListScope = "https://www.googleapis.com/auth/calendar.calendarlist.readonly", EventsScope = "https://www.googleapis.com/auth/calendar.events.owned.readonly";

    private static readonly HashSet<string?> Known = ["invalid_request", "invalid_client", "invalid_grant", "invalid_scope", "unauthorized_client", "unsupported_grant_type", "redirect_uri_mismatch", "admin_policy_enforced", "temporarily_unavailable", "server_error"];
    private static readonly HashSet<string?> Reasons = ["authError", "rateLimitExceeded", "userRateLimitExceeded", "quotaExceeded", "dailyLimitExceeded", "accessNotConfigured", "insufficientPermissions", "forbidden", "notFound", "backendError"];
    private readonly ConnectionStore store = store;

    public override string Service => ConnectionStore.Google;
    public override string Name => "Google Calendar";
    public override string Prefix => ConnectionStore.GooglePrefix;
    protected override string Company => "Google";
    protected override string ClientName => Client;
    protected override Uri Api => new("https://www.googleapis.com/calendar/v3/");
    protected override string Try => "users/me/calendarList?maxResults=1&fields=items(id)";

    private string Id => configuration["Google:ClientId"]?.Trim() ?? "";
    private string Secret => configuration["Google:ClientSecret"]?.Trim() ?? "";

    public override bool IsOffered => IsSetUp(configuration);

    private static bool IsSetUp(IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration["Google:ClientId"]) && !string.IsNullOrWhiteSpace(configuration["Google:ClientSecret"]);

    /// <summary>The other site the Connect button's post ends up at, for the content policy; none while Google isn't set up.</summary>
    public static string? AgreesAt(IConfiguration configuration) => IsSetUp(configuration) ? new Uri(Authorize(configuration)).GetLeftPart(UriPartial.Authority) : null;

    /// <summary>Where they're sent to agree. Given otherwise only by a test, whose browser is to reach a stand-in.</summary>
    private static string Authorize(IConfiguration configuration) => configuration["Google:Authorize"] ?? "https://accounts.google.com/o/oauth2/v2/auth";

    protected override Task<(string Endpoint, Dictionary<string, string?> Asks)> AuthorizationAsync(CancellationToken ct) => Task.FromResult((Authorize(configuration), new Dictionary<string, string?>
    {
        // Offline for a refresh token; asked each time so there's always one, and which account, as a shared tablet may know several.
        ["client_id"] = Id, ["scope"] = $"{ListScope} {EventsScope}", ["access_type"] = "offline", ["prompt"] = "consent select_account",
    }));

    protected override Task<string> TokenEndpointAsync(Dictionary<string, string> asks, CancellationToken ct)
    {
        if (!IsOffered) throw new ConnectionException("Foyer isn't set up for Google at the moment.");
        (asks["client_id"], asks["client_secret"]) = (Id, Secret);
        return Task.FromResult("https://oauth2.googleapis.com/token");
    }

    protected override ConnectionException Refused(JsonElement answer, string grant)
    {
        // Only its name for what's wrong, never the sentence with it.
        var why = Text(answer, "error");
        log.LogWarning("Google refused a {Grant}: {Error}.", grant, Known.Contains(why) ? why : "another error");
        return why switch
        {
            // Taken back, run out, unused for six months, or given to an app still being tested, more than a week ago.
            "invalid_grant" => new ConnectionException("Google wants you to agree again.", again: true),
            "invalid_client" => new ConnectionException("Google didn't accept Foyer's client ID and secret."),
            _ => new ConnectionException("Google didn't accept the connection."),
        };
    }

    protected override async Task<string> AccountAsync(Given given, Guid person, string subject, CancellationToken ct)
    {
        // Each permission can be refused by itself.
        var granted = Text(given.Answer, "scope")?.Split(' ') ?? [];
        if (!granted.Contains(ListScope) || !granted.Contains(EventsScope)) throw new ConnectionException("Foyer needs both of the calendar permissions Google asks about. Try again and tick both.");
        // Their main calendar's id is their address, and the only thing about them that's asked.
        using var list = await ReadAsync(given.Access, "users/me/calendarList?maxResults=250&fields=items(id,primary)", ct);
        var main = list.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray().FirstOrDefault(c => Is(c, "primary")) : default;

        if (Text(main, "id") is not { Length: > 0 } account) throw new ConnectionException("Foyer couldn't read a calendar in that account.");
        // Google can't say whether it's the one signed in to Foyer with. One account is one person's here, at least.
        if (await store.IsAnothersAsync(Service, account, person, ct)) throw new ConnectionException("Someone else here has connected that Google account. Choose your own.");
        return account;
    }

    protected override async Task<ConnectionException> WhyAsync(HttpResponseMessage response, bool one, CancellationToken ct)
    {
        var reason = await ReasonAsync(response, ct);
        if (response.StatusCode != HttpStatusCode.OK && !(one && response.StatusCode == HttpStatusCode.NotFound)) log.LogWarning("Google answered {Status}: {Reason}.", (int)response.StatusCode, Known.Contains(reason) || Reasons.Contains(reason) ? reason : "another reason");
        return (response.StatusCode, reason) switch
        {
            (HttpStatusCode.TooManyRequests, _) or (HttpStatusCode.Forbidden, "rateLimitExceeded" or "userRateLimitExceeded" or "quotaExceeded" or "dailyLimitExceeded") => new ConnectionException("Google asked Foyer to slow down. It's tried again later.", slow: true),
            (HttpStatusCode.Unauthorized, _) or (HttpStatusCode.Forbidden, "insufficientPermissions") => new ConnectionException("Google won't let Foyer see this any more.", again: true),
            (HttpStatusCode.Forbidden, "accessNotConfigured") => new ConnectionException("The Google Calendar API isn't switched on for Foyer at Google."),
            (HttpStatusCode.Forbidden or HttpStatusCode.NotFound, _) when one => new ConnectionException("Google no longer has it.", onlyThis: true),
            _ => NotAsExpected(),
        };
    }

    private static async Task<string?> ReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return answer.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object && error.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
                ? Text(errors[0], "reason") : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    protected override void Mark(HttpRequestMessage request) => request.Options.Set(Calendar.WebCalendars.Secret, true);

    public override async Task<IReadOnlyList<ListedCalendar>> CalendarsAsync(ConnectionEntity connection, CancellationToken ct) =>
        Theirs(await AllOfAsync(connection, "users/me/calendarList?maxResults=250&showHidden=true&fields=items(id,summary,summaryOverride,primary,accessRole,dataOwner),nextPageToken", false, ct))
            ?? throw NotAsExpected();

    /// <summary>Their own, and no one else's that's shared with them or that they've subscribed to. Null without a main one, which everyone has.</summary>
    internal static IReadOnlyList<ListedCalendar>? Theirs(IReadOnlyList<JsonElement> listed)
    {
        if (listed.Where(c => Is(c, "primary")).Take(2).ToList() is not [var first] || Text(first, "id") is not { Length: > 0 } main) return null;
        var theirs = new List<ListedCalendar>();
        foreach (var c in listed)
        {
            if (Text(c, "id") is not { Length: > 0 and <= 490 } id) continue;
            var (primary, owner) = (Is(c, "primary"), Text(c, "dataOwner"));
            // Who it belongs to is said of the calendars people make, and not of anyone's main one, whose id is its owner's address.
            var mine = owner is not null && string.Equals(owner, main, StringComparison.OrdinalIgnoreCase);
            if (!primary && (Text(c, "accessRole") != "owner" || (!mine && (owner is not null || !id.EndsWith("@group.calendar.google.com", StringComparison.Ordinal))))) continue;
            var name = Text(c, "summaryOverride") ?? Text(c, "summary");
            // A main calendar is named after its address until it's called something else.
            theirs.Add(new(id, Cut(primary && (name is null || name == id) ? "Calendar" : name ?? "Calendar", 200), primary, primary || mine));
        }

        return theirs;
    }

    public override async Task<List<CalendarEventEntity>> EventsAsync(ConnectionEntity connection, CalendarEntity calendar, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var details = calendar.Sharing == CalendarEntity.Full ? ",summary,location,visibility" : "";
        // Each time of a repeating one by itself, moved ones where they were moved to; cancelled ones are left out unless asked for.
        var path = $"calendars/{Uri.EscapeDataString(calendar.SourceId[Prefix.Length..])}/events?singleEvents=true&timeMin={Day(from)}&timeMax={Day(to)}&maxResults=2500" +
            $"&fields=items(status,start,end,transparency,attendees(self,responseStatus){details}),nextPageToken";
        return [.. (await AllOfAsync(connection, path, true, ct)).Select(e => Read(e, calendar)).OfType<CalendarEventEntity>()];
        static string Day(DateTimeOffset at) => Uri.EscapeDataString(at.UtcDateTime.ToString("yyyy-MM-dd'T'00:00:00'Z'", CultureInfo.InvariantCulture));
    }

    private Task<List<JsonElement>> AllOfAsync(ConnectionEntity connection, string path, bool one, CancellationToken ct) =>
        AllAsync(connection, path, "items", answer => Text(answer, "nextPageToken") is { Length: > 0 } token ? $"{path}&pageToken={Uri.EscapeDataString(token)}" : null, one, ct);

    internal static CalendarEventEntity? Read(JsonElement e, CalendarEntity calendar)
    {
        if (Text(e, "status") == "cancelled" || When(e, "start") is not { } start || When(e, "end") is not { } end || start.AllDay != end.AllDay || end.At < start.At || Declined(e)) return null;
        // Marked private or confidential, or something not known here: only that they're busy.
        var full = calendar.Sharing == CalendarEntity.Full && (!e.TryGetProperty("visibility", out _) || Text(e, "visibility") is "default" or "public");
        // Something that leaves them free, like a birthday, says nothing when all it can say is "busy".
        if (!full && Text(e, "transparency") == "transparent") return null;
        return new()
        {
            Id = Guid.CreateVersion7(), CalendarId = calendar.Id, StartsAt = start.At, EndsAt = end.At, AllDay = start.AllDay,
            Title = full ? Cut(Text(e, "summary") is { Length: > 0 } said ? said : "No title", 300) : null,
            Place = full && Text(e, "location") is { Length: > 0 } place ? Cut(place, 300) : null,
        };
    }

    /// <summary>Asked to something, and said no.</summary>
    private static bool Declined(JsonElement e) => e.TryGetProperty("attendees", out var all) && all.ValueKind == JsonValueKind.Array && all.EnumerateArray().Any(a => Is(a, "self") && Text(a, "responseStatus") == "declined");

    /// <summary>A day, for something that lasts all day, or a time with how far it is from UTC.</summary>
    private static (DateTimeOffset At, bool AllDay)? When(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var at)) return null;
        if (DateOnly.TryParseExact(Text(at, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return (new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), true);
        return DateTimeOffset.TryParse(Text(at, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) ? (when, false) : null;
    }
}
