using System.Net;
using System.Text;
using Google.Protobuf;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Web;

namespace Prospera.UnitTests.Exports;

/// <summary>Reading every page of transactions while someone changes them. Each reading here is two pages.</summary>
public class AllTransactionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (int Total, string[] Ids) Page(int total, params string[] ids) => (total, ids);

    private static async Task<(AllTransactions Read, int Calls)> ReadAsync(params (int Total, string[] Ids)[] pages) => await ReadAsync(new Chosen(), 1000, pages);

    private static async Task<(AllTransactions Read, int Calls)> ReadAsync(Chosen settings, int most, params (int Total, string[] Ids)[] pages)
    {
        using var server = new Pages(most, pages);
        using var http = new HttpClient(server) { BaseAddress = new("http://localhost/") };
        return (await new ProsperaApiClient(http, settings).ListAllTransactionsAsync(new(), Ct), server.Calls);
    }

    private static string Ids(AllTransactions read) => string.Concat(read.Rows.Select(t => t.Id));

    [Fact]
    public async Task Nothing_changes_so_once_is_enough()
    {
        var (read, calls) = await ReadAsync(Page(4, "a", "b"), Page(4, "c", "d"));

        Assert.Equal(("abcd", true, 2), (Ids(read), read.Complete, calls));
    }

    [Fact]
    public async Task One_that_moved_past_the_reader_is_read_again()
    {
        // d was given a newer date after the first page, so the second no longer has it.
        var (read, calls) = await ReadAsync(Page(4, "a", "b"), Page(4, "c"), Page(4, "d", "a"), Page(4, "b", "c"));

        Assert.Equal(("dabc", true, 4), (Ids(read), read.Complete, calls));
    }

    [Fact]
    public async Task One_that_moved_ahead_of_the_reader_is_there_once()
    {
        // a was given an older date after the first page. All four are there, but a is an old copy the first time.
        var (read, _) = await ReadAsync(Page(4, "a", "b"), Page(4, "c", "a", "d"), Page(4, "b", "c"), Page(4, "a", "d"));

        Assert.Equal(("bcad", true), (Ids(read), read.Complete));
    }

    [Fact]
    public async Task One_missing_isnt_hidden_by_one_added()
    {
        // d moved past the reader and e was added behind it: four were counted at first, and four came.
        var (read, _) = await ReadAsync(Page(4, "a", "b"), Page(5, "c", "e"), Page(5, "d", "a", "b"), Page(5, "c", "e"));

        Assert.Equal(("dabce", true), (Ids(read), read.Complete));
    }

    [Fact]
    public async Task Says_so_when_they_never_hold_still()
    {
        var (read, calls) = await ReadAsync(Page(4, "a", "b"), Page(4, "c"), Page(4, "a", "b"), Page(4, "c"), Page(4, "a", "b"), Page(4, "c", "a"));

        Assert.Equal(("bca", false, 6), (Ids(read), read.Complete, calls));
    }

    [Fact, Setting("prospera.own_api_tries"), Setting("prospera.page_most")]
    public async Task Tries_as_often_and_asks_for_as_many_at_a_time_as_is_set()
    {
        var settings = new Chosen().With(ProsperaSettings.OwnApiTries, 1).With(ProsperaSettings.PageMost, 400);
        var (read, calls) = await ReadAsync(settings, 400, Page(4, "a", "b"), Page(4, "c"));

        Assert.Equal(("abc", false, 2), (Ids(read), read.Complete, calls));
    }

    private sealed class Pages(int most, (int Total, string[] Ids)[] pages) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // The first page of a reading is asked for without a token.
            Assert.Equal(Calls % 2 == 1, request.RequestUri!.Query.Contains("page_token=next", StringComparison.Ordinal));
            Assert.Contains($"page_size={most}", request.RequestUri.Query, StringComparison.Ordinal);
            var (total, ids) = pages[Calls++];
            var page = new ListTransactionsResponse { TotalCount = total, NextPageToken = Calls % 2 == 1 ? "next" : "", Transactions = { ids.Select(i => new Transaction { Id = i }) } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonFormatter.Default.Format(page), Encoding.UTF8, "application/json") });
        }
    }
}
