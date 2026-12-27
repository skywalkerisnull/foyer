namespace Feeding.Module.Tests;

/// <summary>A time typed into a form, read where the family is. The two odd nights of 2026 in Sydney are 5 April and 4 October.</summary>
public class LocalTimesTests
{
    private static readonly TimeZoneInfo Sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
    private static DateTime Utc(string at) => DateTime.Parse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);
    private static DateTime? Read(string local, string? was = null) =>
        LocalTimes.TryToUtc(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture), Sydney, was is null ? null : Utc(was), out var utc) ? utc : null;

    [Fact]
    public void Summer_and_winter_each_use_their_own_offset()
    {
        Assert.Equal(Utc("2026-01-09T22:30Z"), Read("2026-01-10T09:30"));
        Assert.Equal(Utc("2026-07-09T23:30Z"), Read("2026-07-10T09:30"));
    }

    [Fact]
    public void A_time_the_clocks_skipped_isnt_one() => Assert.Null(Read("2026-10-04T02:30"));

    [Fact]
    public void A_repeated_time_stays_the_one_it_was_else_its_the_first()
    {
        Assert.Equal(Utc("2026-04-04T15:30Z"), Read("2026-04-05T02:30"));
        Assert.Equal(Utc("2026-04-04T16:30Z"), Read("2026-04-05T02:30", "2026-04-04T16:30Z"));
        Assert.Equal(Utc("2026-04-04T15:30Z"), Read("2026-04-05T02:30", "2026-04-04T16:45Z"));
    }

    [Fact]
    public void A_day_starts_when_its_first_minute_exists()
    {
        Assert.Equal(Utc("2026-10-03T14:00Z"), LocalTimes.StartOf(new(2026, 10, 4), Sydney));
        // Santiago's clocks go from 24:00 to 01:00.
        var santiago = TimeZoneInfo.FindSystemTimeZoneById("America/Santiago");
        Assert.Equal(Utc("2026-09-06T04:00Z"), LocalTimes.StartOf(new(2026, 9, 6), santiago));
    }
}
