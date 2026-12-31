using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Foyer.Tests;

/// <summary>Stands in for the services outside: a Home Assistant at 192.168.1.20 and Microsoft Graph. Signing in at Microsoft goes to the mock provider.</summary>
public sealed class Outside : HttpMessageHandler
{
    public const string HouseToken = "a.good-token";

    private readonly HttpMessageInvoker provider = new(new SocketsHttpHandler { AllowAutoRedirect = false });

    public bool Answering { get; set; } = true;
    public bool HouseTokenGood { get; set; } = true;
    /// <summary>Its token was made by someone who isn't an administrator there.</summary>
    public bool HouseUserMayTell { get; set; } = true;
    /// <summary>What it says of any state asked for, in place of the garden's.</summary>
    public string? OddState { get; set; }
    /// <summary>What it says for a path, in place of the usual: a forecast's has its kind after it, "/api/services/weather/get_forecasts hourly".</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, string> HouseSays { get; } = new();
    /// <summary>Graph refuses this many calls that have a token, as it does one taken back early.</summary>
    public int GraphRefuses { get; set; }
    /// <summary>What Graph gives for an address, by what it has in it: the first that fits.</summary>
    public List<(string Has, string Answer)> Graph { get; } = [];
    public System.Collections.Concurrent.ConcurrentQueue<string> GraphAsked { get; } = new();
    /// <summary>What Microsoft answers a sign-in's code with, when it isn't a token.</summary>
    public string? CodeRefused { get; set; }
    /// <summary>What calendars.example answers, by path: a calendar's text, or a status in place of one.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, (HttpStatusCode Status, string Text)> Calendars { get; } = new();
    public HttpRequestMessage? CalendarAsked { get; private set; }
    /// <summary>What Microsoft says to a refresh token: null for yes.</summary>
    public string? RefreshRefused { get; set; }
    public System.Collections.Concurrent.ConcurrentQueue<(string Path, string Body)> Heard { get; } = new();
    public System.Collections.Concurrent.ConcurrentQueue<string> TokenRequests { get; } = new();

    /// <summary>What Google gives for an address, by what it has in it: the first that fits.</summary>
    public List<(string Has, string Answer)> Google { get; } = [];
    public System.Collections.Concurrent.ConcurrentQueue<string> GoogleAsked { get; } = new();
    public System.Collections.Concurrent.ConcurrentQueue<string> GoogleTokenRequests { get; } = new();
    /// <summary>What Google says to a refresh token: null for yes.</summary>
    public string? GoogleRefreshRefused { get; set; }
    /// <summary>What Google says they agreed to.</summary>
    public string GoogleScope { get; set; } = "https://www.googleapis.com/auth/calendar.calendarlist.readonly https://www.googleapis.com/auth/calendar.events.owned.readonly";
    /// <summary>Whose account is agreed with: the id of its main calendar.</summary>
    public string GoogleAccount { get; set; } = "alex@example.com";
    /// <summary>How long the access tokens Google gives last, in seconds.</summary>
    public int GoogleLasts { get; set; } = 3600;
    /// <summary>What Google answers every question about calendars with, when it isn't what's asked for.</summary>
    public (HttpStatusCode Status, string Reason)? GoogleSays { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!Answering) throw new HttpRequestException("Nobody's home.");
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var (host, path) = (request.RequestUri!.Host, request.RequestUri.AbsolutePath);
        if (host == "192.168.1.20")
        {
            if (!HouseTokenGood || request.Headers.Authorization is not { Scheme: "Bearer", Parameter: HouseToken }) return Say(HttpStatusCode.Unauthorized, "401: Unauthorized");
            if (!HouseUserMayTell && path.StartsWith("/api/events/", StringComparison.Ordinal)) return Say(HttpStatusCode.Unauthorized, "401: Unauthorized");
            Heard.Enqueue((path, body));
            if (OddState is { } odd && path.StartsWith("/api/states/", StringComparison.Ordinal)) return Say(HttpStatusCode.OK, odd);
            var asked = path == "/api/services/weather/get_forecasts" ? $"{path} {System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("type").GetString()}" : path.StartsWith("/api/history/", StringComparison.Ordinal) ? "/api/history " + System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["filter_entity_id"] : path;
            if (HouseSays.TryGetValue(asked, out var says)) return Say(HttpStatusCode.OK, says);
            // As it does of a weather that has no forecast of that kind.
            if (path.StartsWith("/api/services/", StringComparison.Ordinal)) return Say(HttpStatusCode.InternalServerError, "500 Internal Server Error");
            return path switch
            {
                "/api/config" => Say(HttpStatusCode.OK, """{"location_name":"Our place","version":"2026.12.1"}"""),
                "/api/states/sensor.garden" => Say(HttpStatusCode.OK, """{"entity_id":"sensor.garden","state":"18.5","attributes":{"unit_of_measurement":"°C"},"last_changed":"2026-12-27T08:00:00+00:00"}"""),
                _ when path.StartsWith("/api/events/", StringComparison.Ordinal) => Say(HttpStatusCode.OK, """{"message":"Event fired."}"""),
                _ => Say(HttpStatusCode.NotFound, """{"message":"Entity not found."}"""),
            };
        }

        if (host == "calendars.example")
        {
            CalendarAsked = request;
            var (status, text) = Calendars.TryGetValue(request.RequestUri.PathAndQuery, out var there) ? there : (HttpStatusCode.NotFound, "Nothing here");
            return Say(status, text);
        }

        if (host == "192.168.1.30") return Say(HttpStatusCode.OK, "<html>A printer</html>");
        if (host == "192.168.1.31") return Say(HttpStatusCode.OK, "[]");
        // Nothing for Google ever goes further than here.
        if (host == "oauth2.googleapis.com")
        {
            GoogleTokenRequests.Enqueue(body);
            if (GoogleRefreshRefused is { } no && body.Contains("grant_type=refresh_token", StringComparison.Ordinal)) return Say(HttpStatusCode.BadRequest, $$"""{"error":"{{no}}","error_description":"Token has been expired or revoked."}""");
            var refresh = body.Contains("grant_type=authorization_code", StringComparison.Ordinal) ? "\"refresh_token\":\"google-refresh-token\"," : "";
            return Say(HttpStatusCode.OK, $$"""{"access_token":"google-access-token-made-up","expires_in":{{GoogleLasts}},{{refresh}}"scope":"{{GoogleScope}}","token_type":"Bearer"}""");
        }

        if (host == "www.googleapis.com")
        {
            var asks = Uri.UnescapeDataString(request.RequestUri.PathAndQuery);
            GoogleAsked.Enqueue(asks);
            if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter.Length: > 20 }) return Say(HttpStatusCode.Unauthorized, """{"error":{"errors":[{"reason":"authError"}],"code":401}}""");
            if (GoogleSays is { } says) return Say(says.Status, $$$"""{"error":{"errors":[{"reason":"{{{says.Reason}}}"}],"code":{{{(int)says.Status}}}}}""");
            if (Google.ToList().FirstOrDefault(g => asks.Contains(g.Has, StringComparison.Ordinal)) is { Has: not null } found) return found.Answer == "404" ? Say(HttpStatusCode.NotFound, "{}") : Say(HttpStatusCode.OK, found.Answer);
            return Say(HttpStatusCode.OK, path == "/calendar/v3/users/me/calendarList" ? $$"""{"items":[{"id":"{{GoogleAccount}}","summary":"{{GoogleAccount}}","primary":true,"accessRole":"owner"}]}""" : """{"items":[]}""");
        }

        if (host.EndsWith(".google.com", StringComparison.Ordinal) || host.EndsWith(".googleapis.com", StringComparison.Ordinal)) throw new HttpRequestException("Google isn't asked from a test.");

        if (host == "graph.microsoft.com")
        {
            if (GraphRefuses > 0)
            {
                GraphRefuses--;
                return Say(HttpStatusCode.Unauthorized, "{}");
            }

            GraphAsked.Enqueue(Uri.UnescapeDataString(request.RequestUri.PathAndQuery));
            if (request.Headers.Authorization is { Parameter.Length: > 20 } && Graph.ToList().FirstOrDefault(g => Uri.UnescapeDataString(request.RequestUri.PathAndQuery).Contains(g.Has, StringComparison.Ordinal)) is { Has: not null } given) return given.Answer == "404" ? Say(HttpStatusCode.NotFound, "{}") : Say(HttpStatusCode.OK, given.Answer);
            return request.Headers.Authorization is not { Scheme: "Bearer", Parameter.Length: > 20 } ? Say(HttpStatusCode.Unauthorized, "{}")
                : path == "/v1.0/me" ? Say(HttpStatusCode.OK, """{"displayName":"Sam","userPrincipalName":"sam@example.com"}""") : Say(HttpStatusCode.OK, """{"value":[]}""");
        }

        TokenRequests.Enqueue(body);
        if (CodeRefused is { } refusal && body.Contains("grant_type=authorization_code", StringComparison.Ordinal)) return Say(HttpStatusCode.BadRequest, refusal);
        if (RefreshRefused is { } why && body.Contains("grant_type=refresh_token", StringComparison.Ordinal)) return Say(HttpStatusCode.BadRequest, $$"""{"error":"{{why}}"}""");
        using var again = new HttpRequestMessage(request.Method, request.RequestUri) { Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/x-www-form-urlencoded")) };
        return await provider.SendAsync(again, ct);
    }

    private static HttpResponseMessage Say(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
