namespace Mise.Server.Plans;

/// <summary>Which meals a list buys for: a week's (by the week each is bought in), or those of some days (by their dates).</summary>
public readonly record struct ShoppingScope(DateOnly From, DateOnly Until, bool IsWeek)
{
    /// <summary>The most days a list can be for.</summary>
    public const int MostDays = 28;

    public static ShoppingScope Week(DateOnly start) => new(start, start.AddDays(6), true);
    public static ShoppingScope Days(DateOnly from, DateOnly until) => new(from, until, false);

    /// <summary>The last day of a list from <paramref name="today"/>, by <c>mise.shop_ahead</c>: a number of days with today one of them, or "week" for as long as this week goes.</summary>
    public static DateOnly Ahead(DateOnly today, string ahead, DayOfWeek starts) =>
        int.TryParse(ahead, out var days) ? today.AddDays(days - 1) : Weeks.StartOf(today, starts).AddDays(6);
}
