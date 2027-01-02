namespace Foyer.UnitTests;

/// <summary>When work that's due is run next (ADR-0030).</summary>
public sealed class MomentsTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Its_time_from_then_until_its_too_late_and_the_earliest_to_come_is_next()
    {
        var moments = new Moments(Now);
        Assert.True(moments.IsDue(Now));
        Assert.True(moments.IsDue(Now.AddDays(-9)));
        Assert.True(moments.IsDue(Now.AddMinutes(-5), TimeSpan.FromMinutes(5)));
        Assert.False(moments.IsDue(Now.AddMinutes(-6), TimeSpan.FromMinutes(5)));
        // What's over, or too late, isn't come back to.
        Assert.Null(moments.Next);

        Assert.False(moments.IsDue(Now.AddMinutes(30), TimeSpan.FromMinutes(5)));
        Assert.False(moments.IsDue(Now.AddMinutes(10)));
        Assert.False(moments.IsDue(Now.AddMinutes(20)));
        Assert.Equal(Now.AddMinutes(10), moments.Next);
        moments.LookAgainAt(null);
        moments.LookAgainAt(Now.AddMinutes(7));
        Assert.Equal(Now.AddMinutes(7), moments.Next);
        // What a home says by its own clock is kept in UTC: the database takes no other.
        moments.LookAgainAt(Now.AddMinutes(5).ToOffset(TimeSpan.FromHours(10)));
        Assert.Equal((Now.AddMinutes(5), TimeSpan.Zero), (moments.Next!.Value, moments.Next.Value.Offset));
    }

    [Theory]
    [InlineData("2027-01-02T12:00Z", "2027-01-02T17:00Z")] // 10 pm in Brisbane
    [InlineData("2027-01-02T16:30Z", "2027-01-02T17:00Z")] // half past two in the morning
    [InlineData("2027-01-02T17:30Z", "2027-01-03T17:00Z")]
    public void Clearing_up_is_done_at_night_after_a_day_it_was_used(string now, string from)
    {
        var (at, zone) = (DateTimeOffset.Parse(from, System.Globalization.CultureInfo.InvariantCulture), TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"));
        var moments = new Moments(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
        moments.LookAgainTonight(zone);
        Assert.InRange(moments.Next!.Value, at, at.AddHours(1));
        var unused = new Moments(Now, isUsed: false);
        unused.LookAgainTonight(zone);
        Assert.Null(unused.Next);
    }
}
