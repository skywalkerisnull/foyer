using System.Security.Claims;
using System.Text;
using Feeding.Contracts.V1;
using Feeding.Models;
using Feeding.Module;
using Feeding.Module.Api;
using Feeding.Module.Web;
using Feeding.Module.Web.Partials;
using Foyer;
using Foyer.Tests;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foyer.UnitTests;

/// <summary>A nappy with no size said, what each way of logging shows, and what a form changes of one already recorded.</summary>
public sealed class FeedingNappyTests
{
    private static readonly Household Home = new(new Here(), new Ways(new Chosen(), new HttpContextAccessor()), TimeProvider.System);

    private static Nappy Recorded(NappySize wet, NappySize dirty) => new()
    {
        Id = 1, Time = Timestamp.FromDateTime(new(2026, 7, 3, 1, 0, 0, DateTimeKind.Utc)), Wet = wet, Dirty = dirty,
        Bowels = dirty == NappySize.Unspecified ? Bowels.Unspecified : Bowels.Dry, Colour = dirty == NappySize.Unspecified ? NappyColour.Unspecified : NappyColour.Blood,
        UpdateTime = Timestamp.FromDateTime(new(2026, 7, 3, 1, 0, 0, DateTimeKind.Utc)),
    };

    private static Nappy Filled(Nappy record, Posted posted)
    {
        var errors = new Dictionary<string, string>();
        new Forms(Home).Fill(record, posted, errors);
        Assert.Empty(errors);
        return record;
    }

    private static Posted Basic(Nappy record, bool wet, bool dirty)
    {
        var opened = new Forms(Home).Of(record);
        var fields = new Dictionary<string, string> { ["basic"] = "1", ["date"] = opened["date"], ["time"] = opened["time"], ["notes"] = "" };
        if (wet) fields["had_wet"] = "true";
        if (dirty) fields["had_dirty"] = "true";
        return new(fields);
    }

    /// <summary>The column is text. A name it didn't know would make a build from before fail on reading the row; a number doesn't.</summary>
    [Fact]
    public void No_size_is_kept_as_a_number_which_the_build_before_reads()
    {
        var column = new EnumToStringConverter<NappiesType>();
        Assert.Equal("3", column.ConvertToProvider(NappySizes.NotSaid));
        Assert.Equal(NappySizes.NotSaid, column.ConvertFromProvider("3"));
        Assert.False(System.Enum.IsDefined(NappySizes.NotSaid));
        Assert.Equal(["S", "M", "L"], System.Enum.GetNames<NappiesType>());
    }

    [Theory]
    [InlineData(NappySize.NotSaid, NappySize.Unspecified, "Wet")]
    [InlineData(NappySize.Unspecified, NappySize.NotSaid, "Dirty")]
    [InlineData(NappySize.NotSaid, NappySize.NotSaid, "Wet and Dirty")]
    [InlineData(NappySize.Large, NappySize.NotSaid, "Wet L and Dirty")]
    public void Its_said_with_no_size(NappySize wet, NappySize dirty, string words)
    {
        var said = Feeding.Module.Web.Words.Of(Recorded(wet, dirty));
        Assert.Equal(Feeding.Module.Web.Words.List(words.Split(" and ")), said);
    }

    [Fact]
    public void The_basic_form_keeps_what_a_fuller_record_has()
    {
        var kept = Filled(Recorded(NappySize.Small, NappySize.Large), Basic(Recorded(NappySize.Small, NappySize.Large), wet: true, dirty: true));
        Assert.Equal((NappySize.Small, NappySize.Large, Bowels.Dry, NappyColour.Blood), (kept.Wet, kept.Dirty, kept.Bowels, kept.Colour));
        var less = Filled(Recorded(NappySize.Small, NappySize.Large), Basic(Recorded(NappySize.Small, NappySize.Large), wet: true, dirty: false));
        Assert.Equal((NappySize.Small, NappySize.Unspecified, Bowels.Unspecified, NappyColour.Unspecified), (less.Wet, less.Dirty, less.Bowels, less.Colour));
        var fresh = Filled(new Nappy(), Basic(Recorded(NappySize.Unspecified, NappySize.Unspecified), wet: true, dirty: false));
        Assert.Equal((NappySize.NotSaid, NappySize.Unspecified), (fresh.Wet, fresh.Dirty));
    }

    /// <summary>The full form has nothing chosen for one with no size, and saving it says no more than before.</summary>
    [Fact]
    public void The_full_form_may_save_one_with_no_size()
    {
        var record = Recorded(NappySize.NotSaid, NappySize.Unspecified);
        var opened = new Forms(Home).Of(record);
        var saved = Filled(record.Clone(), new(new Dictionary<string, string> { ["date"] = opened["date"], ["time"] = opened["time"], ["dirty"] = "0", ["notes"] = "" }));
        Assert.Equal((NappySize.NotSaid, NappySize.Unspecified), (saved.Wet, saved.Dirty));
        var said = Filled(record.Clone(), new(new Dictionary<string, string> { ["date"] = opened["date"], ["time"] = opened["time"], ["wet"] = "2", ["dirty"] = "0", ["notes"] = "" }));
        Assert.Equal(NappySize.Medium, said.Wet);
    }

    [Fact]
    public void A_table_says_yes_for_one_with_no_size_and_reads_it_back()
    {
        var table = new TableFile(null!, TimeZoneInfo.Utc, new DateTime(2026, 7, 4, 0, 0, 0, DateTimeKind.Utc));
        Assert.True(table.Read([TableFile.Csv(Encoding.UTF8.GetBytes("When,Wet,Dirty\n2026-07-03 01:00,Yes,\n2026-07-03 02:00,M,Yes\n"))!]));
        Assert.Empty(table.Problems);
        Assert.Equal([(NappySizes.NotSaid, null), (NappiesType.M, NappySizes.NotSaid)], table.Nappies.Select(n => (n.WetNappies, n.DirtyNappies)));
    }

    [Fact]
    public async Task Today_once_theyre_not_logged_says_nothing_of_the_last_one()
    {
        var nappy = Recorded(NappySize.Small, NappySize.Unspecified);
        var (none, had) = (new Chosen().With(FeedingSettings.NappyLogging, Ways.NotLogged), new GetTodayResponse { LastNappy = nappy, Nappies = 1, Wet = 1 });
        var usual = await FeedingLookTests.DrawAsync<TodayBody>("/feeding/today", [], today: had);
        Assert.Contains("Last nappy", usual, StringComparison.Ordinal);
        Assert.Contains("/feeding/log/nappy", usual, StringComparison.Ordinal);
        // One today is still counted.
        var stopped = await FeedingLookTests.DrawAsync<TodayBody>("/feeding/today", [], today: had, settings: none);
        Assert.DoesNotContain("Last nappy", stopped, StringComparison.Ordinal);
        Assert.DoesNotContain("/feeding/log/nappy", stopped, StringComparison.Ordinal);
        Assert.Contains("<dt>Nappies</dt>", stopped, StringComparison.Ordinal);
        Assert.DoesNotContain("<dt>Nappies</dt>", await FeedingLookTests.DrawAsync<TodayBody>("/feeding/today", [], today: new(), settings: none), StringComparison.Ordinal);
    }

    private sealed class Here : IZones
    {
        public TimeZoneInfo Home => TimeZoneInfo.Utc;
        public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(TimeZoneInfo.Utc);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(TimeZoneInfo.Utc);
    }
}
