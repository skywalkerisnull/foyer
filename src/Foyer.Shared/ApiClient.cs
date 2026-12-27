using System.Net;
using System.Text;
using System.Text.Json;
using Google.Protobuf;

namespace Foyer;

/// <summary>The API refused the caller's token: the browser session must sign in again.</summary>
public sealed class ApiUnauthorizedException() : Exception("The API rejected the session's access token.");

/// <summary>The API forbade the call for the caller's role.</summary>
public sealed class ApiForbiddenException() : Exception("The API forbade the call.");

public sealed class ApiNotFoundException() : Exception("Not found.");

/// <summary>INVALID_ARGUMENT from the API, with its per-field messages.</summary>
public sealed class ApiValidationException(string message, IReadOnlyDictionary<string, string> fields) : Exception(message)
{
    public IReadOnlyDictionary<string, string> Fields { get; } = fields;
}

/// <summary>
/// How a part's pages reach their data: the API's REST/JSON routes, the same ones any other client uses. Derive from it and
/// register with <c>AddFoyerApiClient</c>, which adds the address and the person's own token.
/// </summary>
public abstract class ApiClient(HttpClient http)
{
    private static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    protected async Task<T> SendAsync<T>(HttpMethod method, string url, IMessage? body, CancellationToken ct) where T : IMessage, new()
    {
        using var content = body is null ? null : new StringContent(JsonFormatter.Default.Format(body), Encoding.UTF8, "application/json");
        return await SendContentAsync<T>(method, url, content, ct);
    }

    /// <summary>For a body too big to hold as a message.</summary>
    protected async Task<T> SendContentAsync<T>(HttpMethod method, string url, HttpContent? body, CancellationToken ct) where T : IMessage, new()
    {
        using var request = new HttpRequestMessage(method, url) { Content = body };
        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized: throw new ApiUnauthorizedException();
            case HttpStatusCode.Forbidden: throw new ApiForbiddenException();
            case HttpStatusCode.NotFound: throw new ApiNotFoundException();
            case HttpStatusCode.BadRequest: throw ToValidation(text);
        }

        response.EnsureSuccessStatusCode();
        return Parser.Parse<T>(text.Length == 0 ? "{}" : text);
    }

    /// <summary>Reads google.rpc.Status JSON, pulling BadRequest field violations out of its details.</summary>
    private static ApiValidationException ToValidation(string json)
    {
        var fields = new Dictionary<string, string>();
        var message = "The request was invalid.";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } msg) message = msg;
            if (doc.RootElement.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (!detail.TryGetProperty("fieldViolations", out var violations)) continue;
                    foreach (var v in violations.EnumerateArray())
                    {
                        var field = v.TryGetProperty("field", out var f) ? f.GetString() ?? "" : "";
                        var description = v.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                        fields[field] = description;
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return new ApiValidationException(message, fields);
    }
}
