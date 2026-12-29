using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.UnitTests.Feeds;

/// <summary>When somebody is told of a feed, and that everything that can go wrong has words.</summary>
public sealed class FeedTextTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);

    [Theory]
    [InlineData(3, 3, true)]
    [InlineData(2, 5, false)] // seldom fetched
    [InlineData(9, 2, false)] // fetched often in two days
    public void A_difference_is_told_after_three_fetches_and_three_days(int fetches, int daysAgo, bool isTold) =>
        Assert.Equal(isTold, FeedText.IsOff(new() { OffCount = fetches, OffSince = Today.AddDays(-daysAgo).ToProto() }, Today));

    [Theory]
    [InlineData(14, true)]
    [InlineData(15, false)]
    [InlineData(-1, true)]
    public void An_approval_that_ends_is_told_two_weeks_before(int days, bool isTold) =>
        Assert.Equal(isTold, FeedText.EndsSoon(new() { ApprovedUntil = Today.AddDays(days).ToProto() }, Today));

    [Fact]
    public void Everything_that_can_be_wrong_is_said_and_names_nothing_but_the_company_and_the_bank()
    {
        foreach (var trouble in Enum.GetValues<BankFeedTrouble>().Where(t => t != BankFeedTrouble.Unspecified))
        {
            var feed = new BankFeed { Name = "Private name", ProviderName = "Example feeds", Trouble = trouble };
            var bank = new BankFeedBank { Name = "Example Bank", Trouble = trouble };
            foreach (var said in (string[])[FeedText.Of(feed), FeedText.Of(feed, bank)])
            {
                Assert.EndsWith(".", said, StringComparison.Ordinal);
                Assert.DoesNotContain("Private name", said, StringComparison.Ordinal);
            }
        }
    }
}
