using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;
using Mise.Server.Plans;

namespace Mise.Server.Household;

/// <summary>
/// Who is who, by Foyer's ids (step 6b of docs/design/homes-apart.md, and step 5 of ADR-0014's order). Mise's people are each linked to one of Foyer's, and what a sign-in did has Foyer's id beside it. A link
/// is made only from a sign-in Foyer knows, never from a name: whoever is left is asked about on "Are these the same people?". The version before reads and writes the sign-ins alone, so those stay until step 14.
/// </summary>
public sealed class PeopleByPerson(MiseDbContext db, IPeople foyer)
{
    /// <summary>Puts Foyer's id beside each sign-in that has none, as Foyer starts. A sign-in that's nobody's any more stays without one.</summary>
    public async Task FillAsync(CancellationToken ct)
    {
        var subjects = await db.People.Where(p => p.HomePersonId == null && p.Subject != null).Select(p => p.Subject!)
            .Union(db.Absences.Where(x => x.CreatedByPersonId == null).Select(x => x.CreatedBy))
            .Union(db.ColesSends.Where(x => x.SentByPersonId == null).Select(x => x.SentBy))
            .Union(db.CookOnce.Where(x => x.SaidByPersonId == null).Select(x => x.SaidBy))
            .Union(db.MealEntries.Where(x => x.CreatedByPersonId == null).Select(x => x.CreatedBy))
            .Union(db.ShoppedWeeks.Where(x => x.ShoppedByPersonId == null).Select(x => x.ShoppedBy))
            .Union(db.ShoppingGot.Where(x => x.ByPersonId == null).Select(x => x.By))
            .Union(db.ShoppingHome.Where(x => x.ByPersonId == null).Select(x => x.By))
            .Union(db.ShoppingSends.Where(x => x.ByPersonId == null).Select(x => x.By))
            .Union(db.ShoppingStarts.Where(x => x.ByPersonId == null).Select(x => x.By))
            .Union(db.ShoppingStarts.Where(x => x.UndoneByPersonId == null).Select(x => x.UndoneBy))
            .Union(db.WeekChanges.Where(x => x.ChangedByPersonId == null).Select(x => x.ChangedBy))
            .Where(s => s != "").ToListAsync(ct);
        if (subjects.Count == 0) return;
        var whose = await foyer.WhoseAsync(subjects, ct);
        if (whose.Count == 0) return;

        var people = await db.People.ToListAsync(ct);
        var taken = people.Where(p => p.HomePersonId != null).Select(p => p.HomePersonId!.Value).ToHashSet();
        foreach (var person in people.Where(p => p.HomePersonId == null && p.Subject != null))
        {
            if (whose.TryGetValue(person.Subject!, out var id) && taken.Add(id)) person.HomePersonId = id;
        }

        await db.SaveChangesAsync(ct);
        foreach (var (subject, who) in whose)
        {
            Guid? id = who;
            await db.Absences.Where(x => x.CreatedByPersonId == null && x.CreatedBy == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedByPersonId, id), ct);
            await db.ColesSends.Where(x => x.SentByPersonId == null && x.SentBy == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.SentByPersonId, id), ct);
            await db.CookOnce.Where(x => x.SaidByPersonId == null && x.SaidBy == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.SaidByPersonId, id), ct);
            await db.MealEntries.Where(x => x.CreatedByPersonId == null && x.CreatedBy == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedByPersonId, id), ct);
            await db.ShoppedWeeks.Where(x => x.ShoppedByPersonId == null && x.ShoppedBy == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.ShoppedByPersonId, id), ct);
            await db.ShoppingGot.Where(x => x.ByPersonId == null && x.By == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.ByPersonId, id), ct);
            await db.ShoppingHome.Where(x => x.ByPersonId == null && x.By == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.ByPersonId, id), ct);
            await db.ShoppingSends.Where(x => x.ByPersonId == null && x.By == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.ByPersonId, id), ct);
            await db.ShoppingStarts.Where(x => x.ByPersonId == null && x.By == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.ByPersonId, id), ct);
            await db.ShoppingStarts.Where(x => x.UndoneByPersonId == null && x.UndoneBy == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.UndoneByPersonId, id), ct);
            await db.WeekChanges.Where(x => x.ChangedByPersonId == null && x.ChangedBy == subject).ExecuteUpdateAsync(u => u.SetProperty(x => x.ChangedByPersonId, id), ct);
        }
    }
}

/// <summary>
/// What Mise answers as Foyer's people are linked, removed and made one. What's kept about someone is what they can't eat and won't, and their days out: those are taken out on Mise's own page before they're
/// removed. Who did something is left with nobody as they go.
/// </summary>
public sealed class MisePeople(MiseDbContext db, TimeProvider clock, MealServings servings) : IAboutPeople
{
    public string Module => MiseModule.Id;

    public Task<bool> HoldsAsync(Guid person, CancellationToken ct) =>
        db.People.AnyAsync(p => p.HomePersonId == person && (p.Allergies.Length > 0 || p.Dislikes.Length > 0 || db.Absences.Any(a => a.PersonId == p.Id)), ct);

    public Task<bool> PointsAtAsync(Guid person, CancellationToken ct) => db.AnyNamesAsync(MergedPeople.HomeNaming(db), person, ct);

    public async Task<IReadOnlyList<PartPerson>> UnlinkedAsync(CancellationToken ct) =>
        [.. (await db.People.AsNoTracking().Where(p => p.HomePersonId == null).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct)).Select(p => new PartPerson(p.Id.ToString(), p.Name))];

    public async Task<bool> LinkAsync(string id, Guid person, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var ours)) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync(PersonDirectory.Turn, ct);
        if (await db.People.AnyAsync(p => p.HomePersonId == person, ct) || await db.People.FirstOrDefaultAsync(p => p.Id == ours && p.HomePersonId == null, ct) is not { } them) return false;
        them.HomePersonId = person;
        them.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task MoveAsync(Guid from, Guid to, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync(PersonDirectory.Turn, ct);
        var other = await db.People.FirstOrDefaultAsync(p => p.HomePersonId == from, ct);
        var kept = await db.People.FirstOrDefaultAsync(p => p.HomePersonId == to, ct);
        var two = other is not null && kept is not null;
        if (two) await MergedPeople.FoldAsync(db, kept!, other!, clock.GetUtcNow(), ct);
        await db.GiveRowsAsync(MergedPeople.HomeNaming(db), from, to, ct);
        if (two) await servings.ReconcileFreezerFromTodayAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
