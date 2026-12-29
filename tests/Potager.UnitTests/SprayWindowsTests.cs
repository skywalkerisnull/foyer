using Potager.Api;
using Potager.Notifications;
using Potager.Rules;

namespace Potager.UnitTests;

public class SprayWindowsTests
{
    // Eleven hours ahead, and nowhere in particular.
    private static readonly TimeZoneInfo Home = TimeZoneInfo.CreateCustomTimeZone("Mallee", TimeSpan.FromHours(11), "Mallee", "Mallee");

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2027, 1, day, hour, minute, 0, TimeSpan.FromHours(11));
    private static SpraySpell Window(int day, int from, int to) => new(At(day, from), At(day, from).AddHours(to - from));
    private static SpraySpell? Tell(DateTimeOffset now, params SpraySpell[] windows) => SprayWindows.Tell(now, Home, windows, SprayTelling.Usual);

    [Fact]
    public void An_hour_before_it_starts()
    {
        var window = Window(5, 9, 12);
        Assert.Null(Tell(At(5, 7, 59), window));
        Assert.Equal(window, Tell(At(5, 8), window));
        // The forecast has changed since: there's still an hour of it, or there isn't.
        Assert.Equal(window, Tell(At(5, 11), window));
        Assert.Null(Tell(At(5, 11, 1), window));
    }

    [Fact]
    public void The_evening_before_for_a_morning()
    {
        var window = Window(6, 9, 12);
        Assert.Null(Tell(At(5, 17, 59), window));
        Assert.Equal(window, Tell(At(5, 18), window));
        Assert.Null(Tell(At(5, 18), Window(6, 13, 15)));
        Assert.Null(Tell(At(4, 18), window));
    }

    [Theory]
    [InlineData(21), InlineData(23), InlineData(3), InlineData(5)]
    public void Nobody_is_woken_for_it(int hour) => Assert.Null(Tell(At(5, hour), Window(5, hour, hour + 1), Window(6, 7, 11)));

    [Fact, Setting("potager.spray_tell_before"), Setting("potager.spray_tell_from"), Setting("potager.spray_tell_evening"), Setting("potager.spray_tell_to")]
    public void The_home_has_its_own_hours_to_be_told_in()
    {
        Assert.Equal(SprayTelling.Usual, new Chosen().SprayHours());
        var theirs = new Chosen((GardenSettings.SprayTellBefore, 3), (GardenSettings.SprayTellFrom, new TimeOnly(8, 0)), (GardenSettings.SprayTellEvening, new TimeOnly(16, 0)), (GardenSettings.SprayTellTo, new TimeOnly(20, 0))).SprayHours();
        SpraySpell? Told(DateTimeOffset now, SpraySpell window) => SprayWindows.Tell(now, Home, [window], theirs);
        var (morning, noon) = (Window(6, 9, 12), Window(5, 12, 13));
        Assert.Equal((null, noon, noon, null), (Told(At(5, 8, 59), noon), Told(At(5, 9), noon), Told(At(5, 12), noon), Told(At(5, 12, 1), noon)));
        Assert.Equal((null, morning, null), (Told(At(5, 15, 59), morning), Told(At(5, 16), morning), Told(At(5, 20), morning)));
        Assert.Equal((null, morning), (Told(At(6, 7, 59), morning), Told(At(6, 8), morning)));
    }

    [Fact]
    [Setting("home.clock")]
    public void Each_is_told_by_a_clock_of_their_own()
    {
        var (settings, clock) = (new Theirs(), new GardenClock(new Morning(), new Zones()));
        var notices = new SprayNotices(null!, null!, clock, new(null!, settings, clock), settings);
        Assert.Equal("The weather looks suitable to spray today, Tuesday, 9 am to noon", notices.Words("robin", Window(5, 9, 12), null).Title);
        Assert.Equal("The weather looks suitable to spray today, Tuesday, 09:00 to 12:00", notices.Words("alex", Window(5, 9, 12), null).Title);
    }

    private sealed class Theirs : ISettings
    {
        public T Get<T>(Setting<T> setting, Whom whom = default) => setting.Of(setting.Id == HouseSettings.Clock.Id && whom.SignIn == "alex" ? "24" : setting.Usual);
    }

    private sealed class Morning : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => At(5, 8);
    }

    private sealed class Zones : IZones
    {
        public TimeZoneInfo Home => SprayWindowsTests.Home;
        public Task<TimeZoneInfo> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    [Theory]
    [InlineData(29, "today, Tuesday"), InlineData(30, "tomorrow, Wednesday"), InlineData(31, "Thursday 31 December")]
    public void Each_time_offered_names_its_day(int day, string says) => Assert.Equal(says, SprayRules.Day(new(2026, 12, day), new(2026, 12, 29)));

    /// <summary>With its day, so a page that's read another day is known for an old one.</summary>
    [Fact]
    public void Until_when_says_which_day() =>
        Assert.Equal(("3 pm on Tuesday", "noon on Wednesday"), (SprayRules.Until(new(2026, 12, 29, 15, 0, 0, TimeSpan.FromHours(10))), SprayRules.Until(new(2026, 12, 30, 12, 0, 0, TimeSpan.FromHours(10)))));
}
