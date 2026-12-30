using System.Net;
using System.Text;

namespace Prospera.UnitTests.Feeds;

/// <summary>Answers as Redbark's documentation says that it does, with invented accounts. Nothing here goes further than this process.</summary>
internal sealed class InventedRedbark(Func<HttpRequestMessage, HttpResponseMessage> says) : HttpMessageHandler, IHttpClientFactory
{
    public const string Key = "rbk_live_invented0123456789";
    public const string OneAccount = "acct_example1";

    public List<HttpRequestMessage> Asked { get; } = [];

    /// <summary>What was asked for after the version, such as "me".</summary>
    public IEnumerable<string> Paths => Asked.Select(r => r.RequestUri!.PathAndQuery["/v2/".Length..]);

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK, int? retryAfter = null, bool isTruncated = false)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (retryAfter is { } seconds) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        if (isTruncated) response.Headers.Add("X-Redbark-Truncated", "true");
        return response;
    }

    public static HttpResponseMessage Refused(int status, string code = "example", int? retryAfter = null) =>
        Json($$$"""{"error":{"type":"example","code":"{{{code}}}","message":"Account 123456789 of Alex Example said no","param":null,"doc_url":"","request_id":"req_1"}}""", (HttpStatusCode)status, retryAfter);

    public static HttpResponseMessage Page(string data, string? next = null, bool isTruncated = false) =>
        Json($$"""{"object":"list","data":[{{data}}],"next_page_url":{{(next is null ? "null" : $"\"{next}\"")}},"previous_page_url":null}""", isTruncated: isTruncated);

    public static string Row(string id, string date, long cents, string words = "EXAMPLE SHOP", string? direction = null, string status = "posted", string currency = "aud", string more = "") =>
        $$$"""{"id":"{{{id}}}","object":"transaction","account":"acct_example1","status":"{{{status}}}","date":"{{{date}}}","post_date":"2026-11-30","description":"{{{words}}}","amount":{"amount":{{{cents}}},"currency":"{{{currency}}}"},"direction":"{{{direction ?? (cents < 0 ? "debit" : "credit")}}}"{{{more}}}}""";

    public static string Connection(string id, string status = "active", string until = "\"2027-03-01T00:00:00.000Z\"", string category = "banking") =>
        $$$"""{"id":"{{{id}}}","object":"connection","provider":"fiskil","category":"{{{category}}}","institution":{"id":"inst_1","name":"Example Bank","logo":null},"status":"{{{status}}}","consent":{"id":"cons_1","status":"active","expires_at":{{{until}}}}}""";

    public static string AccountOf(string connection, string id, string type = "transaction", string name = "Everyday", string status = "available", string currency = "aud", string category = "banking") =>
        $$"""{"id":"{{id}}","object":"account_item","connection":"{{connection}}","provider":"fiskil","category":"{{category}}","name":"{{name}}","nickname":null,"type":"{{type}}","account_number":"xxxx1234","currency":"{{currency}}","status":"{{status}}"}""";

    public HttpClient CreateClient(string name)
    {
        var client = new HttpClient(this, disposeHandler: false);
        Prospera.Server.Feeds.Providers.Redbark.RedbarkClient.Configure(client);
        return client;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Asked.Add(request);
        return Task.FromResult(says(request));
    }
}
