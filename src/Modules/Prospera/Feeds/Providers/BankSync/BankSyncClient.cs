using System.Net;
using System.Text.Json;

namespace Prospera.Server.Feeds.Providers.BankSync;

/// <summary>More payments than one request may ask for.</summary>
internal sealed class RangeTooLargeException : Exception;

/// <summary>The pages changed while they were read, so they have to be read from the first.</summary>
internal sealed class StartPagesAgainException : Exception;

/// <summary>
/// One call to BankSync, and what each of its answers means. It can only ask: there is no way here to send anything but a GET. Nothing BankSync says, and no address, is in what it throws.
/// </summary>
internal sealed class BankSyncClient(HttpClient http, string key, IFeedPace pace, TimeProvider clock)
{
    public const string Name = "prospera-feeds-banksync";
    /// <summary>The most of an answer, once it is unpacked.</summary>
    public const int MostBytes = 16 * 1024 * 1024;
    public static readonly Uri Base = new("https://api.banksync.io/v1/");
    public static readonly Uri App = new("https://app.banksync.io/");

    /// <summary>A limit that is over sooner than this is waited for here, so that what was read already isn't read again.</summary>
    private static readonly TimeSpan WaitHere = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan LongestHold = TimeSpan.FromDays(1);
    private const int MostTries = 3;

    /// <summary>
    /// Only public addresses, as for all that Foyer fetches. No redirect, because the key is a header of our own and .NET takes those along. And no traces: the address has BankSync's ids in it, and
    /// nothing of Foyer's needs to go to them.
    /// </summary>
    public static SocketsHttpHandler CreateHandler()
    {
        var handler = SafeHttp.CreateHandler();
        (handler.AllowAutoRedirect, handler.UseCookies, handler.ActivityHeadersPropagator) = (false, false, null);
        return handler;
    }

    public static void Configure(HttpClient client) => (client.BaseAddress, client.Timeout, client.MaxResponseContentBufferSize) = (Base, TimeSpan.FromMinutes(1), MostBytes);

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

    private async Task<JsonDocument> AskAsync(string address, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Add("X-API-Key", key);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(request, ct);
            var body = await response.Content.ReadAsByteArrayAsync(ct);
            if (response.StatusCode != HttpStatusCode.OK) throw Trouble(response, body);
            var answer = JsonDocument.Parse(body);
            if (answer.RootElement.ValueKind == JsonValueKind.Object && answer.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True) return answer;
            answer.Dispose();
            throw BankSyncProvider.NotUnderstood();
        }
        catch (JsonException)
        {
            throw BankSyncProvider.NotUnderstood();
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

    private Exception Trouble(HttpResponseMessage response, byte[] body)
    {
        var (code, action, seconds, reconnect) = Said(body);
        if (code == "reauth_required" || action == "reconnect") return new FeedException(FeedTrouble.ApprovalNeeded, fixAt: Own(reconnect));
        if (code == "transaction_range_too_large") return new RangeTooLargeException();
        if (action == "restart_pagination") return new StartPagesAgainException();
        return (int)response.StatusCode switch
        {
            401 => new FeedException(FeedTrouble.KeyRefused),
            403 => new FeedException(FeedTrouble.KeyTooWeak),
            404 => new FeedException(FeedTrouble.AccountGone),
            // Documented for this and for pages alone, and nothing said that it was the approval.
            409 => new StartPagesAgainException(),
            // The bank or the company in between has shut the connection, which only somebody at BankSync's own page can open.
            423 => new FeedException(FeedTrouble.ApprovalNeeded, fixAt: Own(reconnect)),
            501 => new FeedException(FeedTrouble.NotSupported),
            429 => new FeedException(FeedTrouble.TryLater, After(response, seconds) ?? TimeSpan.FromMinutes(1)),
            408 or 425 or >= 500 => new FeedException(FeedTrouble.TryLater, After(response, seconds)),
            _ => BankSyncProvider.NotUnderstood(),
        };
    }

    private TimeSpan? After(HttpResponseMessage response, int? seconds)
    {
        var said = response.Headers.RetryAfter is { } header ? header.Delta ?? header.Date - clock.GetUtcNow() : seconds is { } its ? TimeSpan.FromSeconds(its) : null;
        return said is not { } time ? null : time < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : time > LongestHold ? LongestHold : time;
    }

    /// <summary>What a refusal says in the parts that are meant for a program. Whatever else there is, or that can't be read, is left.</summary>
    private static (string? Code, string? Action, int? Seconds, string? Reconnect) Said(byte[] body)
    {
        try
        {
            using var answer = JsonDocument.Parse(body);
            if (answer.RootElement.ValueKind != JsonValueKind.Object) return default;
            var recovery = answer.RootElement.TryGetProperty("recovery", out var its) && its.ValueKind == JsonValueKind.Object ? its : (JsonElement?)null;
            return (BankSyncProvider.Text(answer.RootElement, "code"), recovery is { } r ? BankSyncProvider.Text(r, "action") : null,
                recovery is { } after && after.TryGetProperty("afterSeconds", out var seconds) && seconds.ValueKind == JsonValueKind.Number && seconds.TryGetInt32(out var number) ? number : null,
                BankSyncProvider.Text(answer.RootElement, "reconnectUrl"));
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>An address from outside becomes a link only when it is BankSync's own: somebody will sign in to their bank from there.</summary>
    internal static Uri? Own(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && (uri.IdnHost == "banksync.io" || uri.IdnHost.EndsWith(".banksync.io", StringComparison.Ordinal)) ? uri : null;
}
