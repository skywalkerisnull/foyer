using System.Net;
using System.Text;

namespace Prospera.UnitTests.Feeds;

/// <summary>Answers as BankSync's documentation says that it does, with invented accounts. Nothing here goes further than this process.</summary>
internal sealed class InventedBankSync(Func<HttpRequestMessage, HttpResponseMessage> says) : HttpMessageHandler, IHttpClientFactory
{
    public List<HttpRequestMessage> Asked { get; } = [];

    /// <summary>What was asked for after the version, such as "whoami".</summary>
    public IEnumerable<string> Paths => Asked.Select(r => r.RequestUri!.PathAndQuery["/v1/".Length..]);

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK, int? retryAfter = null)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (retryAfter is { } seconds) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        return response;
    }

    public static HttpResponseMessage Refusal(int status, string more = "", int? retryAfter = null) =>
        Json($$"""{"success":false,"error":"Account 123456789 of Alex Example said no"{{(more.Length == 0 ? "" : "," + more)}}}""", (HttpStatusCode)status, retryAfter);

    public static string Row(string id, string date, string amount, string words = "EXAMPLE SHOP", string more = "\"pending\":false,\"currency\":\"AUD\"") =>
        $$"""{"id":"{{id}}","date":"{{date}}","amount":{{amount}},"description":"{{words}}",{{more}}}""";

    public static HttpResponseMessage Page(string rows, string meta = "\"count\":1", string more = "") => Json($$"""{"success":true,"data":[{{rows}}],"meta":{{{meta}}}{{more}}}""");

    public HttpClient CreateClient(string name)
    {
        var client = new HttpClient(this, disposeHandler: false);
        Prospera.Server.Feeds.Providers.BankSync.BankSyncClient.Configure(client);
        return client;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Asked.Add(request);
        return Task.FromResult(says(request));
    }
}
