using System.Security.Claims;

namespace Foyer.Host.Home;

/// <summary>The setting, read each time it's asked for.</summary>
internal sealed class HouseWeeks(IConfiguration configuration) : IWeeks
{
    public const string Key = "Home:WeekStarts";
    private static readonly DayOfWeek[] Days = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public static Setting Setting { get; } = new("home.week_starts", Key, "Weeks start on", "How the calendar shows weeks and months. Meal plans and budgets keep weeks of their own.", SettingKind.Choice, nameof(DayOfWeek.Monday),
        [.. Days.Select(d => (d.ToString(), d.ToString()))]);

    public DayOfWeek Home => Setting.Read(configuration[Key]) is { } said ? Enum.Parse<DayOfWeek>(said) : DayOfWeek.Monday;

    public Task<DayOfWeek> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);
}
