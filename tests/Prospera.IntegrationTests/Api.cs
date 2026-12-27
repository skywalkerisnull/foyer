using System.Net;
using System.Text;
using System.Text.Json;
using Google.Protobuf;

namespace Prospera.IntegrationTests;

/// <summary>Calls to the REST routes with proto messages, and what a refusal must look like.</summary>
internal static class Api
{
    private static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    /// <summary>Sends a request and reads the answer, which must be a success.</summary>
    public static async Task<T> CallAsync<T>(this HttpClient client, HttpMethod method, string url, IMessage? body = null) where T : IMessage, new()
    {
        using var response = await client.CallRawAsync(method, url, body);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{method} {url}: {(int)response.StatusCode} {text}");
        return Parser.Parse<T>(text);
    }

    public static Task<HttpResponseMessage> CallRawAsync(this HttpClient client, HttpMethod method, string url, IMessage? body = null) =>
        client.SendAsync(new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : new StringContent(JsonFormatter.Default.Format(body), Encoding.UTF8, "application/json"),
        }, TestContext.Current.CancellationToken);

    /// <summary>Asserts the answer is this gRPC status, over HTTP, and returns its JSON.</summary>
    public static async Task<JsonElement> AssertRefusedAsync(this Task<HttpResponseMessage> call, Grpc.Core.StatusCode code)
    {
        using var response = await call;
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(code switch
        {
            Grpc.Core.StatusCode.InvalidArgument or Grpc.Core.StatusCode.FailedPrecondition => HttpStatusCode.BadRequest,
            Grpc.Core.StatusCode.Aborted => HttpStatusCode.Conflict,
            Grpc.Core.StatusCode.NotFound => HttpStatusCode.NotFound,
            Grpc.Core.StatusCode.PermissionDenied => HttpStatusCode.Forbidden,
            _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Add its HTTP status here."),
        }, response.StatusCode);
        var json = JsonDocument.Parse(text).RootElement;
        Assert.Equal((int)code, json.GetProperty("code").GetInt32());
        return json;
    }
}
