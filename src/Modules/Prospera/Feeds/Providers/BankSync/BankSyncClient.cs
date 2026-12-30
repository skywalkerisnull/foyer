using System.Text.Json;

namespace Prospera.Server.Feeds.Providers.BankSync;

/// <summary>One call to BankSync, and what each of its answers means.</summary>
internal sealed class BankSyncClient(HttpClient http, string key, IFeedPace pace, TimeProvider clock) : ProviderClient(http, pace, clock)
{
    public const string Name = "prospera-feeds-banksync";
    public static readonly Uri Base = new("https://api.banksync.io/v1/");
    public static readonly Uri App = new("https://app.banksync.io/");

    public static void Configure(HttpClient client) => Configure(client, Base);

    protected override void Sign(HttpRequestMessage request) => request.Headers.Add("X-API-Key", key);

    protected override void Check(HttpResponseMessage response, JsonElement answer)
    {
        if (!ProviderJson.Object(answer).TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True) throw ProviderJson.NotUnderstood();
    }

    protected override Exception Trouble(HttpResponseMessage response, byte[] body)
    {
        var (code, action, seconds, reconnect) = Said(body, Parts);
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
            _ => ProviderJson.NotUnderstood(),
        };
    }

    /// <summary>The parts of a refusal that are meant for a program. Whatever else there is, is left.</summary>
    private static (string? Code, string? Action, int? Seconds, string? Reconnect) Parts(JsonElement answer)
    {
        var recovery = ProviderJson.Inside(answer, "recovery");
        return (ProviderJson.Text(answer, "code"), recovery is { } r ? ProviderJson.Text(r, "action") : null,
            recovery is { } after && after.TryGetProperty("afterSeconds", out var seconds) && seconds.ValueKind == JsonValueKind.Number && seconds.TryGetInt32(out var number) ? number : null,
            ProviderJson.Text(answer, "reconnectUrl"));
    }

    /// <summary>An address from outside becomes a link only when it is BankSync's own: somebody will sign in to their bank from there.</summary>
    internal static Uri? Own(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && (uri.IdnHost == "banksync.io" || uri.IdnHost.EndsWith(".banksync.io", StringComparison.Ordinal)) ? uri : null;
}
