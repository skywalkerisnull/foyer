using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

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
    // Nothing for someone who hasn't signed in, or has lost their role, whatever was said of them.
    [InlineData(false, false, false, null, null, false)]
    [InlineData(false, true, false, null, true, false)]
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
        using var bell = new HeardBackBell("one", "two");
        bell.Ring();
        bell.Ring();
        await bell.WaitAsync("one", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        // Each part has its own to wait for.
        await bell.WaitAsync("two", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var next = bell.WaitAsync("one", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.False(next.IsCompleted);
        bell.Ring();
        await next;
    }

    /// <summary>The change it follows is saved already. Failing, it would be pressed again: two minutes more on a timer, a harvest picked twice.</summary>
    [Fact]
    public async Task A_withdrawal_that_fails_fails_nothing_else()
    {
        // Nothing listens there.
        await using var db = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Username=nobody;Database=none;Timeout=2").Options);
        await Telling(db).WithdrawAsync("house", "medicine:1", ct: TestContext.Current.CancellationToken);
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Telling(db).WithdrawAsync("house", "medicine:1", ct: stopped.Token));
    }

    /// <summary>Children may share a medicine, and one's dose is never the other's.</summary>
    [Fact]
    public void One_childs_dose_neither_clears_nor_withdraws_anothers()
    {
        var (a, b, medicine) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        const string at = "2026-12-28T04:00Z";
        string about = $"baby:{a}/medicine:{medicine}";
        AttentionKey Key(string about, string? occasion = at) => Notices.KeyOf("house", Due with { About = about, Occasion = occasion }, DateTimeOffset.UnixEpoch);
        var read = AttentionKey.Parse(Key(about).ToString())!;
        Assert.Equal((Key(about), about, at), (read, read.About, read.Occasion));
        // Another child, another medicine, one that only starts the same, and the same letters divided elsewhere.
        string[] others = [$"baby:{b}/medicine:{medicine}", $"baby:{a}/medicine:{b}", about + "1", about[..^1], $"baby:{a}"];
        Assert.All(others, o => Assert.NotEqual(Key(about), Key(o)));
        Assert.NotEqual(Key("baby:1/medicine:2", "3"), Key("baby:1/medicine:", "23"));

        bool Goes(string told, string? occasion, string part = "house") => Notifier.Told("house", about, occasion).Compile()(new NoticeEntity { Part = part, Kind = "due", Tag = "", Item = "", Words = "", About = told, Occasion = at });
        Assert.True(Goes(about, at));
        // Without an occasion, whatever time it was for: an earlier dose was corrected.
        Assert.True(Goes(about, null));
        Assert.False(Goes(about, "2026-12-28T08:00Z"));
        Assert.False(Goes(about, null, "money"));
        Assert.All(others, o => Assert.False(Goes(o, null)));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(" ", "today")]
    [InlineData("medicine\0", null)]
    [InlineData("medicine:1", "2 pm\n")]
    public async Task What_couldnt_be_known_again_is_refused(string about, string? occasion) =>
        await Assert.ThrowsAsync<ArgumentException>(() => Telling(null!).SendOnceAsync("house", new("due", "Due", "When it's due."), "someone", "1", DateTimeOffset.UnixEpoch, new("Title", "Body", "/house", "tag", about, occasion), TestContext.Current.CancellationToken));

    /// <summary>Off, it goes to no phone, without so much as looking for one. What's listed is another matter.</summary>
    [Fact]
    public async Task Push_turned_off_stops_the_phones() =>
        Assert.Equal((0, 0), await Telling(null!, ("Push:Enabled", "false")).SendAsync(Guid.NewGuid(), "house", new("due", "Due", "When it's due."), new("Title", "Body", "/house", "tag"), null, false, TestContext.Current.CancellationToken));

    private static Notifier Telling(HomeDbContext db, params (string Key, string Value)[] settings) =>
        new(db, null!, null!, null!, null!, null!, null!, null!, null!, null!, TimeProvider.System, new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value)).Build(), NullLogger<Notifier>.Instance);
}
