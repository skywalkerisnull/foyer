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
internal sealed class MedicineGrpcService(Records records, MedicationService medicines, IDbContextFactory<FeedingContext> contexts) : MedicineService.MedicineServiceBase
{
    private const string What = "Medicine";

    public override async Task<ListMedicinesResponse> ListMedicines(ListMedicinesRequest request, ServerCallContext context)
    {
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var rows = db.Medicines.AsNoTracking();
        if (request.ShowDeleted) rows = rows.IgnoreQueryFilters();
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
        var row = new MedicineRow();
        Apply(row, sent, await TakenAsync(sent, context.CancellationToken));
        var made = await medicines.CreateMedicineAsync(row);
        return new() { Medicine = await WithStatusAsync(await records.GetAsync<MedicineRow>(made.Id, What, Any, context.CancellationToken)) };
    }

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<UpdateMedicineResponse> UpdateMedicine(UpdateMedicineRequest request, ServerCallContext context)
    {
        var sent = request.Medicine ?? new();
        var taken = await TakenAsync(sent, context.CancellationToken);
        return new() { Medicine = await WithStatusAsync(await records.UpdateAsync<MedicineRow>(sent.Id, sent.UpdateTime, What, Any, row => Apply(row, sent, taken), context.CancellationToken)) };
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
        var row = await records.GetAsync<MedicineRow>(request.Id, What, Any, context.CancellationToken, evenDeleted: true);
        var problems = new Problems();
        // Two of a name would each say when another may be given.
        problems.Unless(!row.IsDeleted || !await TakenAsync(new() { Id = row.Id, Name = row.Name }, context.CancellationToken), "name", $"There's already a medicine called {row.Name}.");
        problems.ThrowIfAny();
        await medicines.RestoreMedicineAsync(request.Id);
        return new() { Medicine = await WithStatusAsync(await records.GetAsync<MedicineRow>(request.Id, What, Any, context.CancellationToken)) };
    }

    private static bool Any(MedicineRow _) => true;

    private async Task<bool> TakenAsync(Medicine sent, CancellationToken ct)
    {
        var name = sent.Name.Trim().ToLowerInvariant();
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Medicines.AnyAsync(m => m.Id != sent.Id && m.Name.ToLower() == name, ct);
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
