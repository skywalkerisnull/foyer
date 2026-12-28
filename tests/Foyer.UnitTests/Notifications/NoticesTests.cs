using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.UnitTests.Notifications;

/// <summary>What people were told, as it's kept.</summary>
public class NoticesTests
{
    private static readonly Notice Due = new("Amoxicillin is due", "5 mL at 2 pm", "/house/medicine", "medicine-1");
    private static Notices With(IDataProtectionProvider keys) => new(null!, keys, null!, null!, null!, null!, TimeProvider.System);

    [Fact]
    public void The_words_are_closed_and_without_the_keys_theres_only_nothing()
    {
        var keys = new EphemeralDataProtectionProvider();
        var kept = With(keys).Close(Due);
        Assert.DoesNotContain("moxicillin", kept, StringComparison.Ordinal);
        Assert.Equal((Due.Title, Due.Body, Due.Path), With(keys).Open(kept));
        // The database restored without them, or something else in its place.
        Assert.Null(With(new EphemeralDataProtectionProvider()).Open(kept));
        foreach (var other in new[] { "", "x", kept[..^3], keys.CreateProtector("foyer.notices.v1").Protect("not json"), keys.CreateProtector("foyer.notices.v1").Protect("[\"one\"]"), keys.CreateProtector("foyer.assistant-asks.v1").Protect("[\"a\",\"b\",\"c\"]") })
        {
            Assert.Null(With(keys).Open(other));
        }
    }

    [Fact]
    public void A_kind_is_listed_for_as_long_as_its_good_for_unless_it_says()
    {
        static double Hours(TimeSpan? goodFor, TimeSpan? listedFor) => new NotificationKind("a", "A", "", GoodFor: goodFor, ListedFor: listedFor).Listed.TotalHours;
        Assert.Equal(1, Hours(null, null));
        Assert.Equal(12, Hours(TimeSpan.FromHours(12), null));
        Assert.Equal(1, Hours(TimeSpan.FromMinutes(5), TimeSpan.FromHours(1)));
        Assert.Equal(0, Hours(TimeSpan.FromHours(12), TimeSpan.Zero));
        Assert.Equal(7 * 24, Hours(null, TimeSpan.FromDays(30)));
    }

    /// <summary>By their latest sign-in: they aren't here to ask.</summary>
    [Theory]
    [InlineData(false, false, false, false, null, true)]
    [InlineData(true, false, false, false, null, false)]
    [InlineData(true, false, false, null, null, false)]
    [InlineData(true, false, false, true, null, true)]
    [InlineData(true, false, false, false, true, true)]
    [InlineData(false, true, false, true, null, false)]
    [InlineData(false, true, false, true, true, true)]
    [InlineData(false, false, true, false, true, false)]
    [InlineData(false, false, false, true, false, false)]
    public void Only_those_who_can_open_the_part_are_told(bool adultsOnly, bool letInOnly, bool noChildren, bool? adult, bool? letIn, bool told) =>
        Assert.Equal(told, Notifier.MayOpen(new PartStatus("house", true, adultsOnly, null, new HashSet<string>(), "", letInOnly, noChildren), adult, letIn));

    [Fact]
    public void A_part_that_fails_is_asked_less_and_less_often()
    {
        Assert.Equal([5, 10, 20, 40], Enumerable.Range(1, 4).Select(n => HeardBackQueue.Gap(n).TotalSeconds));
        Assert.Equal(3600, HeardBackQueue.Gap(1000).TotalSeconds);
    }

    [Fact]
    public async Task Its_own_news_wakes_the_reader_at_once_and_ringing_twice_is_ringing_once()
    {
        using var bell = new HeardBackBell();
        bell.Ring();
        bell.Ring();
        await bell.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var next = bell.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.False(next.IsCompleted);
        bell.Ring();
        await next;
    }
}
