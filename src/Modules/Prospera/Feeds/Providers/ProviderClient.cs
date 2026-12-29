using System.Net;
using System.Text.Json;

namespace Prospera.Server.Feeds.Providers;

/// <summary>More payments than one request may ask for.</summary>
internal sealed class RangeTooLargeException : Exception;

/// <summary>The pages changed while they were read, so they have to be read from the first.</summary>
internal sealed class StartPagesAgainException : Exception;

/// <summary>
/// One call to a provider, and what each of its answers means. It can only ask: there is no way here to send anything but a GET. Nothing the provider says, and no address, is in what it throws.
/// </summary>
internal abstract class ProviderClient(HttpClient http, IFeedPace pace, TimeProvider clock)
{
    /// <summary>The most of an answer, once it is unpacked.</summary>
    public const int MostBytes = 16 * 1024 * 1024;

    /// <summary>A limit that is over sooner than this is waited for here, so that what was read already isn't read again.</summary>
    private static readonly TimeSpan WaitHere = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan LongestHold = TimeSpan.FromDays(1);
    private const int MostTries = 3;

    /// <summary>
    /// Only public addresses, as for all that Foyer fetches. No redirect, because .NET takes a header of our own along, and nobody but the provider may have the key. And no traces: the address has the
    /// provider's ids in it, and nothing of Foyer's needs to go to them.
    /// </summary>
    public static SocketsHttpHandler CreateHandler()
    {
        var handler = SafeHttp.CreateHandler();
        (handler.AllowAutoRedirect, handler.UseCookies, handler.ActivityHeadersPropagator) = (false, false, null);
        return handler;
    }

    public static void Configure(HttpClient client, Uri at) => (client.BaseAddress, client.Timeout, client.MaxResponseContentBufferSize) = (at, TimeSpan.FromMinutes(1), MostBytes);

    public async Task<JsonDocument> GetAsync(string address, CancellationToken ct)
    {
        for (var tries = 1; ; tries++)
        {
            await pace.TurnAsync(ct);
            try
            {
                return await AskAsync(address, ct);
            }
            catch (FeedException ex) when (ex is { Trouble: FeedTrouble.TryLater, After: { } after })
            {
                await pace.HoldAsync(after, ct);
                if (tries == MostTries || after > WaitHere) throw;
            }
        }
    }

    /// <summary>Puts the key and whatever else each request needs on it.</summary>
    protected abstract void Sign(HttpRequestMessage request);

    /// <summary>What a refusal means.</summary>
    protected abstract Exception Trouble(HttpResponseMessage response, byte[] body);

    /// <summary>Throws when an answer that came as a success isn't one to go by.</summary>
    protected abstract void Check(HttpResponseMessage response, JsonElement answer);

    private async Task<JsonDocument> AskAsync(string address, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            Sign(request);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(request, ct);
            var body = await response.Content.ReadAsByteArrayAsync(ct);
            if (response.StatusCode != HttpStatusCode.OK) throw Trouble(response, body);
            var answer = JsonDocument.Parse(body);
            try
            {
                Check(response, answer.RootElement);
                return answer;
            }
            catch
            {
                answer.Dispose();
                throw;
            }
        }
        catch (JsonException)
        {
            throw ProviderJson.NotUnderstood();
        }
        catch (HttpRequestException ex)
        {
            throw new FeedException(ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded ? FeedTrouble.NotUnderstood : FeedTrouble.TryLater);
        }
        catch (IOException)
        {
            throw new FeedException(FeedTrouble.TryLater);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // It took too long.
            throw new FeedException(FeedTrouble.TryLater);
        }
    }

    /// <summary>How long the provider said to leave it alone; null when it didn't.</summary>
    protected TimeSpan? After(HttpResponseMessage response, int? seconds = null)
    {
        var said = response.Headers.RetryAfter is { } header ? header.Delta ?? header.Date - clock.GetUtcNow() : seconds is { } its ? TimeSpan.FromSeconds(its) : null;
        return said is not { } time ? null : time < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : time > LongestHold ? LongestHold : time;
    }

    /// <summary>What a refusal says, for the parts that are meant for a program. Null when it can't be read.</summary>
    protected static T? Said<T>(byte[] body, Func<JsonElement, T> read)
    {
        try
        {
            using var answer = JsonDocument.Parse(body);
            return answer.RootElement.ValueKind == JsonValueKind.Object ? read(answer.RootElement) : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
