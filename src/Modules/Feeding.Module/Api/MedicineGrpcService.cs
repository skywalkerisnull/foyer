using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using MedicineRow = Feeding.Models.Medications.Medicine;
using MedicineState = Feeding.Contracts.V1.MedicineState;
using MedicineStatus = Feeding.Contracts.V1.MedicineStatus;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member)]
internal sealed class MedicineGrpcService(Records records, Turns turns, MedicationService medicines, IDbContextFactory<FeedingContext> contexts) : MedicineService.MedicineServiceBase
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
        var answer = new ListMedicinesResponse();
        foreach (var m in all) answer.Medicines.Add(active.TryGetValue(m.Id, out var status) ? ToContract(m, status) : await WithStatusAsync(m));
        return answer;
    }

    public override async Task<GetMedicineResponse> GetMedicine(GetMedicineRequest request, ServerCallContext context) =>
        new() { Medicine = await WithStatusAsync(await records.GetAsync<MedicineRow>(request.Id, What, Any, context.CancellationToken)) };

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<CreateMedicineResponse> CreateMedicine(CreateMedicineRequest request, ServerCallContext context)
    {
        var sent = request.Medicine ?? new();
        var made = await turns.TakeAsync(Names, async () =>
        {
            var row = new MedicineRow();
            Apply(row, sent, await TakenAsync(sent, context.CancellationToken));
            return await medicines.CreateMedicineAsync(row);
        }, context.CancellationToken);
        return new() { Medicine = await WithStatusAsync(await records.GetAsync<MedicineRow>(made.Id, What, Any, context.CancellationToken)) };
    }

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<UpdateMedicineResponse> UpdateMedicine(UpdateMedicineRequest request, ServerCallContext context)
    {
        var sent = request.Medicine ?? new();
        var changed = await turns.TakeAsync(Names, async () =>
        {
            var taken = await TakenAsync(sent, context.CancellationToken);
            return await records.UpdateAsync<MedicineRow>(sent.Id, sent.UpdateTime, What, Any, async (db, row) =>
            {
                var was = MedicineNames.Key(row.Name);
                // Today's app lets two have one name. Neither is refused for the name it has, or the second could never be stopped.
                Apply(row, sent, taken && MedicineNames.Key(sent.Name) != was);
                var now = MedicineNames.Key(row.Name);
                if (now == was) return;
                // Another medicine once, with doses of its own: they'd count as this one's, and couldn't be told apart again.
                var others = (await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => m.IsDeleted && m.Id != row.Id).Select(m => new { m.Id, m.Name }).ToListAsync(context.CancellationToken)).Where(m => MedicineNames.Key(m.Name) == now).Select(m => m.Id).ToList();
                var problems = new Problems();
                // Whichever child's: a medicine is the household's.
                using var all = WhoseRecords.Everyone();
                problems.Unless(others.Count == 0 || !await db.MedicationDoses.IgnoreQueryFilters([FeedingContext.Deleted]).AnyAsync(d => others.Contains(d.MedicineId), context.CancellationToken),
                    "name", $"A deleted medicine called {row.Name} has doses of its own. Use another name. Or restore that one, but it counts only its own doses: first change the medicine on any recorded here that were {row.Name}.");
                problems.ThrowIfAny();
                // Deleted ones of the old name are this medicine too, and what was given of them goes on counting.
                foreach (var same in (await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => m.IsDeleted && m.Id != row.Id).ToListAsync(context.CancellationToken)).Where(m => MedicineNames.Key(m.Name) == was)) same.Name = row.Name;
            }, context.CancellationToken);
        }, context.CancellationToken);
        return new() { Medicine = await WithStatusAsync(changed) };
    }

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<DeleteMedicineResponse> DeleteMedicine(DeleteMedicineRequest request, ServerCallContext context)
    {
        await records.GetAsync<MedicineRow>(request.Id, What, Any, context.CancellationToken);
        await medicines.DeleteMedicineAsync(request.Id);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<RestoreMedicineResponse> RestoreMedicine(RestoreMedicineRequest request, ServerCallContext context)
    {
        await turns.TakeAsync(Names, () => RestoreAsync(request.Id, context.CancellationToken), context.CancellationToken);
        return new() { Medicine = await WithStatusAsync(await records.GetAsync<MedicineRow>(request.Id, What, Any, context.CancellationToken)) };
    }

    private async Task<bool> RestoreAsync(int id, CancellationToken ct)
    {
        var row = await records.GetAsync<MedicineRow>(id, What, Any, ct, evenDeleted: true);
        var problems = new Problems();
        // Two of a name would each say when another may be given.
        problems.Unless(!row.IsDeleted || !await TakenAsync(new() { Id = row.Id, Name = row.Name }, ct), "name", $"There's already a medicine called {row.Name}.");
        problems.ThrowIfAny();
        await medicines.RestoreMedicineAsync(id);
        return true;
    }

    private static bool Any(MedicineRow _) => true;

    private async Task<bool> TakenAsync(Medicine sent, CancellationToken ct)
    {
        var name = MedicineNames.Key(sent.Name);
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.Medicines.Where(m => m.Id != sent.Id).Select(m => m.Name).ToListAsync(ct)).Any(n => MedicineNames.Key(n) == name);
    }

    private static void Apply(MedicineRow row, Medicine sent, bool taken)
    {
        var problems = new Problems();
        var name = sent.Name.Trim();
        problems.Unless(name.Length > 0, "name", "Enter a name.");
        problems.Unless(name.Length <= 100, "name", "Use 100 characters or fewer.");
        problems.Unless(!taken, "name", $"There's already a medicine called {name}.");
        problems.Unless(sent.IntervalHours is >= 1 and <= 744, "interval_hours", "Use 1 to 744 hours.");
        problems.Unless(!sent.HasMaxDoses || sent.MaxDoses is >= 1 and <= 100, "max_doses", "Use 1 to 100 doses.");
        problems.Unless(!sent.HasPeriodHours || sent.PeriodHours is >= 1 and <= 744, "period_hours", "Use 1 to 744 hours.");
        problems.Unless(sent.HasMaxDoses || !sent.HasPeriodHours, "max_doses", "Say how many doses, or leave out the period.");
        problems.Unless(sent.HasPeriodHours || !sent.HasMaxDoses, "period_hours", "Say in how many hours, or leave out the most doses.");
        var notes = problems.Notes(sent.Notes, row.Notes, 500);
        problems.ThrowIfAny();
        (row.Name, row.IntervalHours, row.Notes, row.IsActive, row.SortOrder) = (name, sent.IntervalHours, notes, sent.Active, sent.SortOrder);
        row.MaxDosesPerPeriod = sent.HasMaxDoses ? sent.MaxDoses : null;
        row.PeriodHours = sent.HasPeriodHours ? sent.PeriodHours : null;
    }

    private async Task<Medicine> WithStatusAsync(MedicineRow m) => ToContract(m, m.IsDeleted ? null : await medicines.GetStatusAsync(m.Id));

    public static Medicine ToContract(MedicineRow m, Feeding.Services.MedicineStatus? status)
    {
        var medicine = new Medicine
        {
            Id = m.Id, Name = m.Name, IntervalHours = m.IntervalHours, Notes = m.Notes ?? "", Active = m.IsActive, SortOrder = m.SortOrder,
            UpdateTime = Records.Version(m).ToTimestamp(), Deleted = m.IsDeleted, Status = status is null ? null : ToContract(status),
        };
        if (m.MaxDosesPerPeriod is { } max) medicine.MaxDoses = max;
        if (m.PeriodHours is { } period) medicine.PeriodHours = period;
        return medicine;
    }

    private static MedicineStatus ToContract(Feeding.Services.MedicineStatus s)
    {
        var interval = s.TimeUntilNextDose is null ? null : s.LastDoseAt?.AddHours(s.Medicine.IntervalHours);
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
