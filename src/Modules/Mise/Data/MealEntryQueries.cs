namespace Mise.Server.Data;

internal static class MealEntryQueries
{
    /// <summary>
    /// Meals cooked from <paramref name="from"/> to <paramref name="to"/>: on the day they're cooked ahead, else their own. Said as two questions and not as one worked out from both columns, which no index
    /// could answer.
    /// </summary>
    public static IQueryable<MealEntryEntity> CookedBetween(this IQueryable<MealEntryEntity> meals, DateOnly from, DateOnly to) =>
        meals.Where(m => (m.CookAheadOn == null && m.Date >= from && m.Date <= to) || (m.CookAheadOn >= from && m.CookAheadOn <= to));
}
