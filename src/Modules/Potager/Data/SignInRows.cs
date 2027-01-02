using Microsoft.EntityFrameworkCore;

namespace Potager.Data;

/// <summary>
/// Who was told and who is waiting, by person and no longer by sign-in (step 6b of docs/design/homes-apart.md). The version before writes the sign-in alone, and its keys are of that, so both are written until step 14, when this goes.
/// </summary>
public sealed class SignInRows(PotagerDbContext db)
{
    /// <summary>Puts the person beside each sign-in that has none, as Foyer starts. A sign-in that's nobody's any more stays without one.</summary>
    public async Task FillAsync(IPeople people, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(people);
        var subjects = await db.FillNotices.Where(n => n.PersonId == null).Select(n => n.Subject).Union(db.SowNotices.Where(n => n.PersonId == null).Select(n => n.Subject))
            .Union(db.FrostNights.Where(n => n.PersonId == null).Select(n => n.Subject)).Union(db.SprayWaits.Where(w => w.PersonId == null).Select(w => w.Subject)).ToListAsync(ct);
        if (subjects.Count == 0) return;
        foreach (var (subject, person) in await people.WhoseAsync(subjects, ct)) await GiveAsync(subject, person, ct);
    }

    /// <summary>
    /// Before something is written for somebody by their sign-in: what it wrote with no person becomes theirs, and what it did while it was another's stays with the other, under a name that's no sign-in's,
    /// as there's one row for each sign-in.
    /// </summary>
    public async Task BeforeWritingAsync(string subject, Guid person, CancellationToken ct)
    {
        await GiveAsync(subject, person, ct);
        await db.FillNotices.Where(n => n.Subject == subject && n.PersonId != null && n.PersonId != person).ExecuteUpdateAsync(s => s.SetProperty(n => n.Subject, n => n.PersonId.ToString()), ct);
        await db.SowNotices.Where(n => n.Subject == subject && n.PersonId != null && n.PersonId != person).ExecuteUpdateAsync(s => s.SetProperty(n => n.Subject, n => n.PersonId.ToString()), ct);
        await db.FrostNights.Where(n => n.Subject == subject && n.PersonId != null && n.PersonId != person).ExecuteUpdateAsync(s => s.SetProperty(n => n.Subject, n => n.PersonId.ToString()), ct);
        await db.SprayWaits.Where(w => w.Subject == subject && w.PersonId != null && w.PersonId != person).ExecuteUpdateAsync(s => s.SetProperty(w => w.Subject, w => w.Id.ToString()), ct);
    }

    /// <summary>What they have already, by a sign-in from before, isn't had twice.</summary>
    private async Task GiveAsync(string subject, Guid person, CancellationToken ct)
    {
        var fills = db.FillNotices.Where(n => n.PersonId == null && n.Subject == subject);
        await fills.Where(n => db.FillNotices.Any(o => o.PersonId == person && o.FillId == n.FillId && o.Empty == n.Empty)).ExecuteDeleteAsync(ct);
        await fills.ExecuteUpdateAsync(s => s.SetProperty(n => n.PersonId, person), ct);
        var sowing = db.SowNotices.Where(n => n.PersonId == null && n.Subject == subject);
        await sowing.Where(n => db.SowNotices.Any(o => o.PersonId == person && o.PlantId == n.PlantId && o.FromOn == n.FromOn && o.LastWeeks == n.LastWeeks)).ExecuteDeleteAsync(ct);
        await sowing.ExecuteUpdateAsync(s => s.SetProperty(n => n.PersonId, person), ct);
        var nights = db.FrostNights.Where(n => n.PersonId == null && n.Subject == subject);
        await nights.Where(n => db.FrostNights.Any(o => o.PersonId == person && o.Night == n.Night)).ExecuteDeleteAsync(ct);
        await nights.ExecuteUpdateAsync(s => s.SetProperty(n => n.PersonId, person), ct);
        await db.SprayWaits.Where(w => w.PersonId == null && w.Subject == subject).ExecuteUpdateAsync(s => s.SetProperty(w => w.PersonId, person), ct);
    }
}
