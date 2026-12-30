using System.Text.Json;

namespace Prospera.Server.Feeds.Providers.Redbark;

/// <summary>One call to Redbark, and what each of its answers means.</summary>
internal sealed class RedbarkClient(HttpClient http, string key, IFeedPace pace, TimeProvider clock) : ProviderClient(http, pace, clock)
{
    public const string Name = "prospera-feeds-redbark";
    /// <summary>The release of its API that this is written for. It has to be on every request, and nothing changes under us until this does.</summary>
    public const string Version = "2026-10-01.wattle";
    public static readonly Uri Base = new("https://api.redbark.com/v2/");
    public static readonly Uri App = new("https://app.redbark.com/");

    public static void Configure(HttpClient client) => Configure(client, Base);

    protected override void Sign(HttpRequestMessage request)
    {
        request.Headers.Authorization = new("Bearer", key);
        request.Headers.Add("Redbark-Version", Version);
    }

    protected override void Check(HttpResponseMessage response, JsonElement answer)
    {
        ProviderJson.Object(answer);
        // It stops at 5,000 payments, newest first, so the oldest are missing.
        if (response.Headers.TryGetValues("X-Redbark-Truncated", out var cut) && cut.Any(c => c.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))) throw new RangeTooLargeException();
    }

    protected override Exception Trouble(HttpResponseMessage response, byte[] body)
    {
        var code = Said(body, answer => ProviderJson.Inside(answer, "error") is { } error ? ProviderJson.Text(error, "code") : null);
        return ((int)response.StatusCode, code) switch
        {
            (400, "transaction_search_incomplete") => new RangeTooLargeException(),
            (400, "not_supported" or "wrong_endpoint_for_category") => new FeedException(FeedTrouble.NotSupported),
            (401, _) => new FeedException(FeedTrouble.KeyRefused),
            // A scope that is missing, a plan without the API, or an address that the key isn't for.
            (403, _) => new FeedException(FeedTrouble.KeyTooWeak),
            (404 or 410, _) => new FeedException(FeedTrouble.AccountGone),
            (429, _) => new FeedException(FeedTrouble.TryLater, After(response) ?? TimeSpan.FromMinutes(1)),
            // 424 is a bank that failed, which its connection says more about when it is for good.
            (408 or 424 or 425 or >= 500, _) => new FeedException(FeedTrouble.TryLater, After(response)),
            _ => ProviderJson.NotUnderstood(),
        };
    }

    /// <summary>Where the next page is, as it can be asked for; null when there is none. Only at the same place of Redbark's own, since the key goes along.</summary>
    /// <param name="page">This page.</param>
    /// <param name="path">What was asked for, such as "accounts".</param>
    internal static string? Next(JsonElement page, string path)
    {
        if (!page.TryGetProperty("next_page_url", out var next) || next.ValueKind == JsonValueKind.Null) return null;
        return next.ValueKind == JsonValueKind.String && Uri.TryCreate(Base, next.GetString(), out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.IdnHost == Base.IdnHost && uri.AbsolutePath == Base.AbsolutePath + path && uri.Fragment.Length == 0 ? uri.PathAndQuery : throw ProviderJson.NotUnderstood();
    }
}
