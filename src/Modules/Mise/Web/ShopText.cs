using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>The shopping page's words for what's been got, sent and started again (en-AU). Pure.</summary>
public static class ShopText
{
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>"today", "yesterday", "Saturday" within the week, else "1 March".</summary>
    public static string Day(DateOnly day, DateOnly today) => (today.DayNumber - day.DayNumber) switch
    {
        0 => "today",
        1 => "yesterday",
        > 1 and < 7 => day.ToString("dddd", Au),
        _ => day.ToString("d MMMM", Au),
    };

    public static string Day(Timestamp at, DateOnly today, IZones zones) => Day(Weeks.LocalDate(at.ToDateTimeOffset(), zones), today);

    /// <summary>"Wednesday 5 to Tuesday 11 March", "Wednesday 5 March" for one day.</summary>
    public static string Days(DateOnly from, DateOnly until) => from == until ? from.ToString("dddd d MMMM", Au)
        : $"{from.ToString(from.Month == until.Month ? "dddd d" : "dddd d MMMM", Au)} to {until.ToString("dddd d MMMM", Au)}";

    /// <summary>What "Change days" offers: until the week ends, or some days from today. Each last day once, so on a Saturday seven days are only "Until Friday".</summary>
    public static IReadOnlyList<(string Text, DateOnly Until)> Choices(DateOnly today, DayOfWeek starts)
    {
        var weekEnd = Weeks.StartOf(today, starts).AddDays(6);
        return
        [
            (weekEnd == today ? "Today" : "Until " + MealText.DayName(weekEnd), weekEnd),
            .. new[] { 3, 5, 7, 14 }.Select(n => ($"{n} days", today.AddDays(n - 1))).Where(c => c.Item2 != weekEnd),
        ];
    }

    /// <summary>"1 meal", "5 meals": those planned for the days, each with its dishes once.</summary>
    public static string Meals(IEnumerable<ShoppingMeal> meals) => meals.Count(m => !m.EarlyPartOnly && m.Entry.WithEntryId.Length == 0) is var n && n == 1 ? "1 meal" : $"{n} meals";

    public static string Things(int n) => n == 1 ? "1 thing" : $"{n} things";

    /// <summary>"400 g got Saturday", "got Saturday"; empty when nothing was.</summary>
    public static string Got(ShoppingItem item, DateOnly today, IZones zones)
    {
        if (item.GotTime is null) return "";
        var day = $"got {Day(item.GotTime, today, zones)}";
        return item.Checked || item.Got.Count == 0 ? day : $"{AmountsOf(item.Got)} {day}";
    }

    /// <summary>What's still to buy of an item some of which is got or at home: "200 g more", "some more"; null when none is.</summary>
    public static string? StillToBuy(ShoppingItem item) => item.Checked || !(item.GotTime is not null || item.Shares.Any(s => s.Covered)) ? null
        : (item.ToBuy.Count == 0 ? "some" : AmountsOf(item.ToBuy)) + (item.GotTime is null ? "" : " more");

    private static string AmountsOf(IEnumerable<Amount> amounts) => string.Join(" + ", amounts.Select(a => Recipes.AmountText.Of(a.Quantity, a.Unit)));

    /// <summary>What was done to the list, beside Undo.</summary>
    public static string Started(ShoppingStart start) => start.Kind switch
    {
        ShoppingStartKind.Fresh => $"Fresh shop: {Things(start.Count)} cleared off the list. What was bought still counts for its meals.",
        ShoppingStartKind.Done => start.Count == 0 ? "Done shopping." : $"Done shopping: {Things(start.Count)} counted as got.",
        _ => $"{Things(start.Count)} unticked.",
    };
}
