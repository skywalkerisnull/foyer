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
        await using var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        // Held, as pointing at them would do: none can go between being read here and having a budget.
        var people = await db.People.Where(p => !db.Budgets.Any(b => b.Id == p.Id)).OrderBy(p => p.Id).ForKeyShare().Select(p => p.Id).ToListAsync(ct);
        await db.InsertAllMissingAsync([.. people.Select(p => new BudgetEntity { Id = p, PersonId = p, StartWeek = week }), new BudgetEntity { Id = joint, StartWeek = week }], ct);
        if (own is not null) await own.CommitAsync(ct);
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
