using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Budgets;

/// <summary>There is a joint budget and one for each person: made at start-up and with the person, so that reading one changes nothing.</summary>
internal static class BudgetSetup
{
    /// <summary>Makes those that aren't there, starting this week. Safe when two requests do it at once.</summary>
    public static async Task AddMissingBudgetsAsync(this ProsperaDbContext db, DateOnly today, CancellationToken ct)
    {
        var (joint, week) = (BudgetEntity.JointId, await new WeekRule(db).WeekStartAsync(today, ct));
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO budgets (id, person_id, start_week) SELECT id, id, {week} FROM people UNION ALL SELECT {joint}, NULL, {week} ON CONFLICT DO NOTHING", ct);
    }

    /// <summary>A new person's budget, to save with them.</summary>
    /// <param name="person">Whose it is.</param>
    /// <param name="week">The first day of the week it starts in.</param>
    public static BudgetEntity For(PersonEntity person, DateOnly week) => new() { Id = person.Id, PersonId = person.Id, StartWeek = week };

    public static async Task AddMissingBudgetsAsync(this IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().AddMissingBudgetsAsync(scope.ServiceProvider.GetRequiredService<HouseholdClock>().Today(), CancellationToken.None);
    }
}
