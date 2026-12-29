using Potager.Rules;

namespace Potager.UnitTests;

public class SprayWindowsTests
{
    // Eleven hours ahead, and nowhere in particular.
    private static readonly TimeZoneInfo Home = TimeZoneInfo.CreateCustomTimeZone("Mallee", TimeSpan.FromHours(11), "Mallee", "Mallee");

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2027, 1, day, hour, minute, 0, TimeSpan.FromHours(11));
    private static SpraySpell Window(int day, int from, int to) => new(At(day, from), At(day, from).AddHours(to - from));
    private static SpraySpell? Tell(DateTimeOffset now, params SpraySpell[] windows) => SprayWindows.Tell(now, Home, windows);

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
}
