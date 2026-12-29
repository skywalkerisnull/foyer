using System.Security.Claims;

namespace Foyer.Host.Home;

internal sealed class HouseWeeks(ISettings settings) : IWeeks
{
    /// <summary>The home's, and anyone's own.</summary>
    public static Setting<DayOfWeek> Setting { get; } =
        Foyer.Setting.Weekday("home.week_starts", "Home:WeekStarts", "Weeks start on", "How the calendar shows weeks and months. Meal plans and budgets keep weeks of their own.", DayOfWeek.Monday) with { Group = "Calendar and weather", Everyday = true, Lowest = SettingLevel.Person, Children = true, Guests = true };

    public DayOfWeek Home => settings.Get(Setting);

    public Task<DayOfWeek> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(settings.Get(Setting, Whom.Person(user)));
}
