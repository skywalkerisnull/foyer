using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The API refused the caller's token: the browser session must sign in again.</summary>
public sealed class ApiUnauthorizedException() : Exception("The API rejected the session's access token.");

/// <summary>The API forbade the call for the caller's role.</summary>
public sealed class ApiForbiddenException() : Exception("The API forbade the call.");

/// <summary>NOT_FOUND from the API.</summary>
public sealed class ApiNotFoundException() : Exception("Not found.");

/// <summary>INVALID_ARGUMENT from the API, with its per-field messages.</summary>
public sealed class ApiValidationException(string message, IReadOnlyDictionary<string, string> fields) : Exception(message)
{
    /// <summary>What is wrong, by the request's proto field name.</summary>
    public IReadOnlyDictionary<string, string> Fields { get; } = fields;
}

/// <summary>FAILED_PRECONDITION from the API: not possible as things stand. The message is for the user.</summary>
public sealed class ApiPreconditionException(string message) : Exception(message);

/// <summary>ABORTED from the API: the record changed since it was opened. The message is for the user.</summary>
public sealed class ApiStaleException(string message) : Exception(message);

/// <summary>
/// The web front end's only way to the data: the API's transcoded REST/JSON routes. Messages are the proto-generated types,
/// in proto3 JSON form.
/// </summary>
public sealed class ProsperaApiClient(HttpClient http)
{
    private static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    /// <summary>Who is signed in; <c>Person</c> is null while the sign-in is linked to nobody.</summary>
    public Task<GetMeResponse> GetMeAsync(CancellationToken ct = default) =>
        SendAsync<GetMeResponse>(HttpMethod.Get, "v1/me", null, ct);

    public Task<Person> LinkMeAsync(LinkMeRequest request, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, "v1/me:link", request, ct);

    public async Task<IReadOnlyList<Person>> ListPeopleAsync(CancellationToken ct = default) =>
        (await SendAsync<ListPeopleResponse>(HttpMethod.Get, "v1/people", null, ct)).People;

    public Task<Person> CreatePersonAsync(CreatePersonRequest request, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, "v1/people", request, ct);

    public Task<Person> RenamePersonAsync(RenamePersonRequest request, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, $"v1/people/{Uri.EscapeDataString(request.Id)}:rename", request, ct);

    public Task DeletePersonAsync(string id, CancellationToken ct = default) =>
        SendAsync<DeletePersonResponse>(HttpMethod.Delete, $"v1/people/{Uri.EscapeDataString(id)}", null, ct);

    public Task<Person> UnlinkPersonAsync(UnlinkPersonRequest request, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, $"v1/people/{Uri.EscapeDataString(request.Id)}:unlink", request, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, IMessage? body, CancellationToken ct) where T : IMessage, new()
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = new StringContent(JsonFormatter.Default.Format(body), Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized: throw new ApiUnauthorizedException();
            case HttpStatusCode.Forbidden: throw new ApiForbiddenException();
            case HttpStatusCode.NotFound: throw new ApiNotFoundException();
            case HttpStatusCode.BadRequest or HttpStatusCode.Conflict: throw ToException(text);
        }

        response.EnsureSuccessStatusCode();
        return Parser.Parse<T>(text.Length == 0 ? "{}" : text);
    }

    /// <summary>Reads google.rpc.Status JSON, pulling BadRequest field violations out of its details.</summary>
    private static Exception ToException(string json)
    {
        var fields = new Dictionary<string, string>();
        var message = "The request was invalid.";
        var code = (int)Google.Rpc.Code.InvalidArgument;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } msg) message = msg;
            if (doc.RootElement.TryGetProperty("code", out var c) && c.TryGetInt32(out var number)) code = number;
            if (doc.RootElement.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (!detail.TryGetProperty("fieldViolations", out var violations)) continue;
                    foreach (var v in violations.EnumerateArray())
                    {
                        var field = v.TryGetProperty("field", out var f) ? f.GetString() ?? "" : "";
                        fields[field] = v.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return (Google.Rpc.Code)code switch
        {
            Google.Rpc.Code.FailedPrecondition => new ApiPreconditionException(message),
            Google.Rpc.Code.Aborted => new ApiStaleException(message),
            _ => new ApiValidationException(message, fields),
        };
    }
}

/// <summary>Forwards the signed-in browser session's access token to the API as a bearer token.</summary>
public sealed class AccessTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (accessor.HttpContext is { } context
            && await context.GetTokenAsync(CookieAuthenticationDefaults.AuthenticationScheme, "access_token") is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await base.SendAsync(request, ct);
    }
}
