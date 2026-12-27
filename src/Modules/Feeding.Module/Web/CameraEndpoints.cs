using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;

namespace Feeding.Module.Web;

/// <summary>
/// The camera's signalling (WHEP, which is HTTP with shapes of its own, so not in a proto): passed to the gateway beside the camera, for whoever may open
/// Feeding. The picture goes from the gateway straight to the browser.
/// </summary>
internal static partial class CameraEndpoints
{
    public const string Client = "feeding-camera";
    private const int Most = 64 * 1024;

    /// <summary>The gateway's whole address for this camera, such as http://mediamtx:8889/nursery/whep. Empty when there isn't one.</summary>
    public static string? Gateway(this IConfiguration configuration) => configuration["Camera:Gateway"] is { Length: > 0 } at ? at.TrimEnd('/') : null;

    public static void MapCamera(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/camera/whep", (HttpContext http, IConfiguration c, IHttpClientFactory clients) => PassAsync(http, c.Gateway(), clients));
        routes.MapMethods("/camera/whep/{session}", ["PATCH", "DELETE"], (string session, HttpContext http, IConfiguration c, IHttpClientFactory clients) =>
            Session().IsMatch(session) ? PassAsync(http, c.Gateway() is { } at ? $"{at}/{session}" : null, clients) : Task.FromResult(Results.NotFound()));
    }

    private static async Task<IResult> PassAsync(HttpContext http, string? to, IHttpClientFactory clients)
    {
        if (to is null) return Results.NotFound();
        if (await ReadAsync(http.Request.Body, http.RequestAborted) is not { } sent) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        using var ask = new HttpRequestMessage(new(http.Request.Method), to);
        if (sent.Length > 0)
        {
            ask.Content = new ByteArrayContent(sent);
            ask.Content.Headers.TryAddWithoutValidation("Content-Type", http.Request.ContentType ?? "application/sdp");
        }

        if (http.Request.Headers.IfMatch is { Count: 1 } tag) ask.Headers.TryAddWithoutValidation("If-Match", tag.ToString());
        try
        {
            using var answer = await clients.CreateClient(Client).SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, http.RequestAborted);
            if (!answer.IsSuccessStatusCode) return Results.StatusCode(StatusCodes.Status502BadGateway);
            if (await ReadAsync(await answer.Content.ReadAsStreamAsync(http.RequestAborted), http.RequestAborted) is not { } came) return Results.StatusCode(StatusCodes.Status502BadGateway);
            http.Response.StatusCode = (int)answer.StatusCode;
            if (answer.Headers.ETag is { } mark) http.Response.Headers.ETag = mark.ToString();
            // Come back this way to say more, or to finish.
            if (answer.Headers.Location?.OriginalString.Split('/')[^1] is { } session && Session().IsMatch(session)) http.Response.Headers.Location = "/feeding/camera/whep/" + session;
            return came.Length == 0 ? Results.Empty : Results.Bytes(came, "application/sdp");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !http.RequestAborted.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>Null when there's more than signalling ever needs.</summary>
    private static async Task<byte[]?> ReadAsync(Stream from, CancellationToken ct)
    {
        var buffer = new byte[Most + 1];
        var read = await from.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return read > Most ? null : buffer[..read];
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,100}$")]
    private static partial Regex Session();
}
