using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using LimitsOf = Feeding.Models.Medications.MedicineLimits;
using MedicineRow = Feeding.Models.Medications.Medicine;
using TheirsRow = Feeding.Models.Medications.MedicineForBaby;
using MedicineState = Feeding.Contracts.V1.MedicineState;
using MedicineStatus = Feeding.Contracts.V1.MedicineStatus;

namespace Feeding.Module.Api;

/// <summary>The household's medicines, each with what's this child's own of it: whether they have it, whether it's being given, and any limits a doctor gave for them.</summary>
[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Medicines)]
internal sealed class MedicineGrpcService(Records records, Turns turns, MedicationService medicines, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes, IFeatures features) : MedicineService.MedicineServiceBase
{
    private const string What = "Medicine";
    private const string Names = "medicines";

    public override async Task<ListMedicinesResponse> ListMedicines(ListMedicinesRequest request, ServerCallContext context)
    {
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var rows = db.Medicines.AsNoTracking();
        if (request.ShowDeleted) rows = rows.IgnoreQueryFilters([FeedingContext.Deleted]);
        var all = await rows.OrderBy(m => m.SortOrder).ThenBy(m => m.Name).ToListAsync(context.CancellationToken);
        var active = (await medicines.GetActiveStatusesAsync()).ToDictionary(s => s.Medicine.Id);
        var theirs = await MedicationService.TheirsAsync(db, context.CancellationToken);
        var answer = new ListMedicinesResponse();
        foreach (var m in all) answer.Medicines.Add(active.TryGetValue(m.Id, out var status) ? ToContract(status) : await WithStatusAsync(m, theirs.GetValueOrDefault(m.Id)));
        return answer;
    }

    public override async Task<GetMedicineResponse> GetMedicine(GetMedicineRequest request, ServerCallContext context) =>
        new() { Medicine = await ReadAsync(request.Id, context.CancellationToken) };

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<CreateMedicineResponse> CreateMedicine(CreateMedicineRequest request, ServerCallContext context)
    {
        var (sent, ct, baby) = (request.Medicine ?? new(), context.CancellationToken, WhoseRecords.Baby);
        var also = request.AlsoBabyIds.Distinct().Where(id => id != baby).ToList();
        var wrong = new Problems();
        var clientId = wrong.ClientId(sent.ClientId);
        wrong.ThrowIfAny();
        var made = await turns.TakeAsync(Names, () => records.MakeOnceAsync(clientId, What, Any, async () =>
        {
            var problems = new Problems();
            await using var db = await contexts.CreateDbContextAsync(ct);
            problems.Unless(also.Count == 0 || await db.Babies.CountAsync(b => also.Contains(b.Id), ct) == also.Count, "also_baby_ids", "Choose from the children there are.");
            problems.Unless(also.All(b => new Used(features, b)[Switches.Medicines]), "also_baby_ids", "Medicines is turned off for one of them in Foyer's settings.");
            var row = new MedicineRow { ClientId = clientId };
            var theirs = new TheirsRow { BabyId = baby, Given = sent.Active };
            if (sent.ForBaby is { } own) ApplyOwn(theirs, own, problems, await OnlyOneAsync(db, ct));
            Apply(row, sent, await TakenAsync(db, sent, ct), problems);
            // For no other child: what's fine for one may be wrong for another, so someone has to say.
            row.ForBabies = [theirs, .. also.Select(id => new TheirsRow { BabyId = id, Given = true })];
            using var each = WhoseRecords.Everyone();
            return await medicines.CreateMedicineAsync(row);
        }, ct), ct);
        return new() { Medicine = await ReadAsync(made.Id, ct) };
    }

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<UpdateMedicineResponse> UpdateMedicine(UpdateMedicineRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Medicine ?? new(), context.CancellationToken);
        await turns.TakeAsync(Names, () => UpdateAsync(sent, ct), ct);
        return new() { Medicine = await ReadAsync(sent.Id, ct) };
    }

    /// <summary>
    /// The medicine and what's this child's of it, read and changed as one. Only what's different is written, so that stopping it for one child
    /// leaves what's open for another as it was.
    /// </summary>
    private async Task<bool> UpdateAsync(Medicine sent, CancellationToken ct)
    {
        var problems = new Problems();
        problems.Unless(sent.UpdateTime is not null, "update_time", "Send the update_time it was read with.");
        problems.ThrowIfAny();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Medicines.FirstOrDefaultAsync(m => m.Id == sent.Id, ct) ?? throw Problems.NotFound(What);
        var theirs = await db.MedicinesForBabies.SingleOrDefaultAsync(f => f.MedicineId == row.Id, ct);
        if (Version(row, theirs) != sent.UpdateTime!.ToDateTime()) throw Problems.Changed();

        // Said once someone gives it, or limits of their own. Changing its name from the page of a child nobody has said has it says nothing.
        if (theirs is null && (sent.Active || sent.ForBaby is { } any && (any.HasIntervalHours || any.HasMaxDoses || any.HasPeriodHours || any.Notes.Trim().Length > 0))) db.Add(theirs = new() { MedicineId = row.Id });
        if (theirs is not null)
        {
            theirs.Given = sent.Active;
            if (sent.ForBaby is { } own) ApplyOwn(theirs, own, problems, await OnlyOneAsync(db, ct));
        }

        var was = MedicineNames.Key(row.Name);
        // Today's app lets two have one name. Neither is refused for the name it has, or the second could never be stopped.
        Apply(row, sent, MedicineNames.Key(sent.Name) == was ? null : await TakenAsync(db, sent, ct), problems);
        var now = MedicineNames.Key(row.Name);
        if (now != was)
        {
            // Another medicine once, with doses of its own: they'd count as this one's, and couldn't be told apart again.
            var deleted = await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => m.IsDeleted && m.Id != row.Id).ToListAsync(ct);
            var others = deleted.Where(m => MedicineNames.Key(m.Name) == now).Select(m => m.Id).ToList();
            // Whichever child's: a medicine is the household's.
            using (WhoseRecords.Everyone())
            {
                problems.Unless(others.Count == 0 || !await db.MedicationDoses.IgnoreQueryFilters([FeedingContext.Deleted]).AnyAsync(d => others.Contains(d.MedicineId), ct),
                    "name", $"A deleted medicine called {row.Name} has doses of its own. Use another name. Or restore that one, but it counts only its own doses: first change the medicine on any recorded here that were {row.Name}.");
            }

            problems.ThrowIfAny();
            // Deleted ones of the old name are this medicine too, and what was given of them goes on counting.
            foreach (var same in deleted.Where(m => MedicineNames.Key(m.Name) == was)) same.Name = row.Name;
        }

        if (!db.ChangeTracker.HasChanges()) return false;
        var at = After(records.Now, sent.UpdateTime.ToDateTime());
        if (db.Entry(row).State == EntityState.Modified)
        {
            // Later than what any child's page was opened with, whatever the clock does: it's changed for them all.
            using var each = WhoseRecords.Everyone();
            row.UpdatedAt = After(at, await db.MedicinesForBabies.Where(f => f.MedicineId == row.Id).MaxAsync(f => f.UpdatedAt ?? (DateTime?)f.CreatedAt, ct) ?? at);
        }
        else if (db.Entry(theirs!).State == EntityState.Modified) theirs!.UpdatedAt = at;
        else theirs!.CreatedAt = at;
        await db.SaveChangesAsync(ct);
        await changes.NotifyDataChanged();
        return true;
    }

    private static DateTime After(DateTime now, DateTime was) => now > was.AddMicroseconds(1) ? now : was.AddMicroseconds(1);

    /// <summary>When either was last changed: a page shows both.</summary>
    private static DateTime Version(MedicineRow row, TheirsRow? theirs) => theirs is not null && (theirs.UpdatedAt ?? theirs.CreatedAt) is var own && own > Records.Version(row) ? own : Records.Version(row);

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<DeleteMedicineResponse> DeleteMedicine(DeleteMedicineRequest request, ServerCallContext context)
    {
        await turns.TakeAsync(Names, async () =>
        {
            await records.GetAsync<MedicineRow>(request.Id, What, Any, context.CancellationToken);
            await medicines.DeleteMedicineAsync(request.Id);
            return true;
        }, context.CancellationToken);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<RestoreMedicineResponse> RestoreMedicine(RestoreMedicineRequest request, ServerCallContext context)
    {
        await turns.TakeAsync(Names, () => RestoreAsync(request.Id, context.CancellationToken), context.CancellationToken);
        return new() { Medicine = await ReadAsync(request.Id, context.CancellationToken) };
    }

    private async Task<bool> RestoreAsync(int id, CancellationToken ct)
    {
        var row = await records.GetAsync<MedicineRow>(id, What, Any, ct, evenDeleted: true);
        var problems = new Problems();
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Two of a name would each say when another may be given.
        problems.Unless(!row.IsDeleted || !(await TakenAsync(db, new() { Id = row.Id, Name = row.Name }, ct) is not null), "name", $"There's already a medicine called {row.Name}.");
        problems.ThrowIfAny();
        await medicines.RestoreMedicineAsync(id);
        return true;
    }

    private static bool Any(MedicineRow _) => true;

    /// <summary>What to say when there's another of that name, or null.</summary>
    private static async Task<string?> TakenAsync(FeedingContext db, Medicine sent, CancellationToken ct)
    {
        var name = MedicineNames.Key(sent.Name);
        var same = (await db.Medicines.Where(m => m.Id != sent.Id).Select(m => new { m.Id, m.Name }).ToListAsync(ct)).Where(m => MedicineNames.Key(m.Name) == name).Select(m => m.Id).ToList();
        if (same.Count == 0) return null;
        return $"There's already a medicine called {sent.Name.Trim()}." + (await db.MedicinesForBabies.AnyAsync(f => same.Contains(f.MedicineId), ct) ? "" : " Nobody has said this child has it: say so in the list of medicines.");
    }

    private static void Apply(MedicineRow row, Medicine sent, string? taken, Problems problems)
    {
        var name = sent.Name.Trim();
        problems.Unless(name.Length > 0, "name", "Enter a name.");
        problems.Unless(name.Length <= 100, "name", "Use 100 characters or fewer.");
        problems.Unless(taken is null, "name", taken ?? "");
        Check(problems, "", sent.IntervalHours, sent.HasMaxDoses ? sent.MaxDoses : null, sent.HasPeriodHours ? sent.PeriodHours : null);
        var notes = problems.Notes(sent.Notes, row.Notes, 500);
        problems.ThrowIfAny();
        (row.Name, row.IntervalHours, row.Notes, row.SortOrder) = (name, sent.IntervalHours, notes, sent.SortOrder);
        row.MaxDosesPerPeriod = sent.HasMaxDoses ? sent.MaxDoses : null;
        row.PeriodHours = sent.HasPeriodHours ? sent.PeriodHours : null;
    }

    /// <summary>
    /// Whether there's only ever been one. While there is, the medicine's usual limits are the only ones: a limit of the child's own beside them would be a
    /// second place to look for the same thing, and to forget. From the second child on each may have their own, and keeps them if the other is deleted.
    /// </summary>
    public static async Task<bool> OnlyOneAsync(FeedingContext db, CancellationToken ct) => await db.Babies.IgnoreQueryFilters([FeedingContext.Deleted]).CountAsync(ct) == 1;

    private static void ApplyOwn(TheirsRow row, MedicineForBaby sent, Problems problems, bool onlyOne)
    {
        if (onlyOne)
        {
            const string Instead = "There's one child, so change the medicine's usual limits instead.";
            problems.Unless(!sent.HasIntervalHours, Own + "interval_hours", Instead);
            problems.Unless(!sent.HasMaxDoses && !sent.HasPeriodHours, Own + "max_doses", Instead);
            problems.Unless(sent.Notes.Trim().Length == 0, Own + "notes", "There's one child, so write it in the medicine's notes instead.");
            problems.ThrowIfAny();
        }

        row.IntervalHours = sent.HasIntervalHours ? sent.IntervalHours : null;
        row.MaxDosesPerPeriod = sent.HasMaxDoses ? sent.MaxDoses : null;
        row.PeriodHours = sent.HasPeriodHours ? sent.PeriodHours : null;
        Check(problems, Own, row.IntervalHours, row.MaxDosesPerPeriod, row.PeriodHours);
        var notes = sent.Notes.Trim();
        problems.Unless(notes.Length <= MostNotes, Own + "notes", $"Use {MostNotes} characters or fewer.");
        row.Notes = notes.Length == 0 ? null : notes;
    }

    private const string Own = "for_baby.";
    private const int MostNotes = 500;

    /// <summary>The same for a child's own as for the usual.</summary>
    private static void Check(Problems problems, string of, int? interval, int? most, int? period)
    {
        problems.Unless(interval is null or (>= 1 and <= 744), of + "interval_hours", "Use 1 to 744 hours.");
        problems.Unless(most is null or (>= 1 and <= 100), of + "max_doses", "Use 1 to 100 doses.");
        problems.Unless(period is null or (>= 1 and <= 744), of + "period_hours", "Use 1 to 744 hours.");
        problems.Unless(most is not null || period is null, of + "max_doses", "Say how many doses, or leave out the period.");
        problems.Unless(period is not null || most is null, of + "period_hours", "Say in how many hours, or leave out the most doses.");
    }

    /// <summary>For a file's: whether they could have been typed here.</summary>
    public static bool Can(TheirsRow row)
    {
        var problems = new Problems();
        Check(problems, "", row.IntervalHours, row.MaxDosesPerPeriod, row.PeriodHours);
        return !problems.Any && (row.Notes?.Length ?? 0) <= MostNotes;
    }

    private async Task<Medicine> ReadAsync(int id, CancellationToken ct)
    {
        var row = await records.GetAsync<MedicineRow>(id, What, Any, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await WithStatusAsync(row, await db.MedicinesForBabies.AsNoTracking().SingleOrDefaultAsync(f => f.MedicineId == id, ct));
    }

    /// <summary>When it may be given is only said for a child who has it.</summary>
    private async Task<Medicine> WithStatusAsync(MedicineRow m, TheirsRow? theirs) => !m.IsDeleted && theirs is not null && await medicines.GetStatusAsync(m.Id) is { } status ? ToContract(status) : ToContract(m, theirs);

    public static Medicine ToContract(Feeding.Services.MedicineStatus status)
    {
        var medicine = ToContract(status.Medicine, status.Theirs);
        medicine.Status = StatusOf(status);
        return medicine;
    }

    public static Medicine ToContract(MedicineRow m, TheirsRow? theirs)
    {
        var holds = LimitsOf.Of(m, theirs);
        var medicine = new Medicine
        {
            Id = m.Id, Name = m.Name, IntervalHours = m.IntervalHours, Notes = m.Notes ?? "", Active = theirs is { Given: true }, SortOrder = m.SortOrder,
            UpdateTime = Version(m, theirs).ToTimestamp(), Deleted = m.IsDeleted, ForBaby = new() { Said = theirs is not null, Notes = theirs?.Notes ?? "", Limits = new() { IntervalHours = holds.IntervalHours } },
        };
        if (m.MaxDosesPerPeriod is { } max) medicine.MaxDoses = max;
        if (m.PeriodHours is { } period) medicine.PeriodHours = period;
        if (theirs?.IntervalHours is { } ownInterval) medicine.ForBaby.IntervalHours = ownInterval;
        if (theirs?.MaxDosesPerPeriod is { } ownMost) medicine.ForBaby.MaxDoses = ownMost;
        if (theirs?.PeriodHours is { } ownPeriod) medicine.ForBaby.PeriodHours = ownPeriod;
        if (holds.MaxDosesPerPeriod is { } most) medicine.ForBaby.Limits.MaxDoses = most;
        if (holds.PeriodHours is { } hours) medicine.ForBaby.Limits.PeriodHours = hours;
        return medicine;
    }

    private static MedicineStatus StatusOf(Feeding.Services.MedicineStatus s)
    {
        var interval = s.TimeUntilNextDose is null ? null : s.LastDoseAt?.AddHours(s.Limits.IntervalHours);
        var next = interval > s.PeriodResetsAt || s.PeriodResetsAt is null ? interval : s.PeriodResetsAt;
        return new()
        {
            State = s.State switch
            {
                Feeding.Services.MedicineState.Safe => MedicineState.Safe,
                Feeding.Services.MedicineState.Waiting => MedicineState.Waiting,
                _ => MedicineState.MaxReached,
            },
            LastDoseTime = s.LastDoseAt?.ToTimestamp(), NextDoseTime = next?.ToTimestamp(), DosesInPeriod = s.DosesInPeriod,
        };
    }
}
