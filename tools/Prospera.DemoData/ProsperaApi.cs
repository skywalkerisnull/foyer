using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Google.Protobuf;

namespace Prospera.DemoData;

/// <summary>Prospera didn't do what was asked. The message is for the person running the tool.</summary>
internal sealed class ApiException(string message, Exception? inner = null, HttpStatusCode? status = null) : Exception(message, inner)
{
    /// <summary>What Prospera answered with; null when there was no answer.</summary>
    public HttpStatusCode? Status => status;
}

/// <summary>Prospera's REST routes with the contract's messages, as any client would call them.</summary>
internal sealed class ProsperaApi(HttpClient http, string token)
{
    private static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    /// <summary>How many requests that could change something were sent, whether or not an answer came back.</summary>
    public int WritesSent { get; private set; }

    public Task<T> GetAsync<T>(string path, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Get, path, null, ct);
    public Task<T> PostAsync<T>(string path, IMessage body, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Post, path, body, ct);
    public Task<T> PutAsync<T>(string path, IMessage body, CancellationToken ct) where T : IMessage, new() => SendAsync<T>(HttpMethod.Put, path, body, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, IMessage? body, CancellationToken ct) where T : IMessage, new()
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(JsonFormatter.Default.Format(body), Encoding.UTF8, "application/json");
            WritesSent++;
        }

        var route = path.Split('?')[0];
        try
        {
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode) throw new ApiException($"Prospera answered {(int)response.StatusCode} to {method} {route}{Reason(text)}.", status: response.StatusCode);
            return Parser.Parse<T>(text);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException($"Prospera couldn't be reached for {method} {route}: {ex.Message}", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ApiException($"Prospera took too long over {method} {route}.", ex);
        }
        catch (Exception ex) when (ex is InvalidProtocolBufferException or InvalidJsonException)
        {
            throw new ApiException($"The answer to {method} {route} wasn't from Prospera's API.", ex);
        }
    }

    private static string Reason(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text);
            return json.RootElement.TryGetProperty("message", out var message) ? $" ({message.GetString()?.TrimEnd('.')})" : "";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return "";
        }
    }
}
