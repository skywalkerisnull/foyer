using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Models.Medications;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member)]
internal sealed class DoseGrpcService(Records records, Turns turns, MedicationService medicines, IFeatures features, IDbContextFactory<FeedingContext> contexts) : DoseService.DoseServiceBase
{
    private const string What = "Dose";

    [NeedsFeature(Switches.Medicines)]
    public override async Task<ListDosesResponse> ListDoses(ListDosesRequest request, ServerCallContext context)
    {
        var (from, to) = new Problems().Range(request.From, request.To, records.Now);
        var medicine = request.MedicineId;
        var rows = await records.ListAsync<MedicationDose>(d => d.AdministeredAt >= from && d.AdministeredAt < to && (medicine == 0 || d.MedicineId == medicine), d => d.AdministeredAt, request.ShowDeleted, context.CancellationToken);
        var names = await NamesAsync(rows, context.CancellationToken);
        return new() { Doses = { rows.Select(d => ToContract(d, names)) } };
    }

    [NeedsFeature(Switches.Medicines)]
    public override async Task<GetDoseResponse> GetDose(GetDoseRequest request, ServerCallContext context) =>
        new() { Dose = await ToContractAsync(await records.GetAsync<MedicationDose>(request.Id, What, Any, context.CancellationToken, request.ShowDeleted), context.CancellationToken) };

    [NoFeature("Of medicines or vitamin D, as it's asked. One that's recorded is always looked at: it says a dose was too soon.")]
    public override async Task<GetDoseCheckResponse> GetDoseCheck(GetDoseCheckRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        var id = problems.ClientId(request.ClientId);
        var at = request.Time?.ToDateTime() ?? records.Now;
        var (which, vitaminD, itself, feed) = (request.MedicineId, request.VitaminD, request.ButId == 0 || request.VitaminD ? (int?)null : request.ButId, request.ButId != 0 && request.VitaminD ? request.ButId : (int?)null);
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        if (id is not null)
        {
            if (await db.MedicationDoses.AsNoTracking().FirstOrDefaultAsync(d => d.ClientId == id, context.CancellationToken) is { } dose) (which, vitaminD, at, itself) = (dose.MedicineId, false, dose.AdministeredAt, dose.Id);
            else if (await db.FeedingEntries.AsNoTracking().FirstOrDefaultAsync(e => e.ClientId == id && e.VitaminDAdministered, context.CancellationToken) is { } entry) (vitaminD, at, feed) = (true, entry.DateTime, entry.Id);
            else throw Problems.NotFound(What);
        }

        // Before it's given, only what can be. On a feed that's recorded, it was.
        if (id is null && feed is null && features.Here() is var used && (vitaminD ? Switches.VitaminD : Switches.Medicines) is var of && !used[of]) throw Problems.NotNow(await WhoseInterceptor.SaysAsync(features, db, of, context.CancellationToken));

        // One recorded may be of a medicine deleted since. One still to be given can't.
        var medicine = vitaminD ? null : await db.Medicines.AsNoTracking().IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(m => m.Id == which && (itself != null || !m.IsDeleted), context.CancellationToken);
        problems.Unless(vitaminD || medicine is not null, "medicine_id", "Choose a medicine.");
        problems.ThrowIfAny();
        var clash = vitaminD ? await medicines.GetVitaminDClashAsync(at, feed) : await medicines.GetClashAsync(which, at, itself);
        medicine ??= clash?.Medicine;
        var theirs = medicine is null ? null : await db.MedicinesForBabies.AsNoTracking().SingleOrDefaultAsync(f => f.MedicineId == medicine.Id, context.CancellationToken);
        var unsaid = !vitaminD && theirs is null;
        return new() { Fine = clash is null && !unsaid, Unsaid = unsaid, Medicine = medicine is null ? null : MedicineGrpcService.ToContract(medicine, theirs), Time = at.ToTimestamp(), NearTime = clash?.Near?.ToTimestamp(), Given = clash?.Given ?? 0, OnFeed = feed is not null };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    [NeedsFeature(Switches.Medicines)]
    public override async Task<CreateDoseResponse> CreateDose(CreateDoseRequest request, ServerCallContext context)
    {
        var dose = request.Dose ?? new();
        var problems = new Problems();
        var id = problems.ClientId(dose.ClientId);
        var time = problems.Time(dose.Time, "time", records.Now);
        var notes = problems.Notes(dose.Notes, null, 500);
        problems.ThrowIfAny();
        // One at a time, or two parents giving it at once would each be told nothing's against it.
        var made = await turns.TakeAsync("doses", () => records.MakeOnceAsync(id, What, Any, async () =>
        {
            // Checked only if it's new. What was given is recorded though its medicine was deleted before this arrived: it counts by name.
            problems.Unless(await IsMedicineAsync(dose.MedicineId, context.CancellationToken, evenDeleted: !request.OnlyIfDue), "medicine_id", "Choose a medicine.");
            problems.ThrowIfAny();
            problems.Unless(!request.OnlyIfDue || await IsSaidAsync(dose.MedicineId, context.CancellationToken), "only_if_due", "Nobody has said this child has that medicine.");
            problems.Unless(!request.OnlyIfDue || await medicines.GetClashAsync(dose.MedicineId, time) is null, "only_if_due", "It's too soon, or more than the most.");
            problems.ThrowIfAny();
            return await medicines.LogDoseAsync(dose.MedicineId, time, notes, clientId: id);
        }, context.CancellationToken), context.CancellationToken);
        return new() { Dose = await ToContractAsync(made, context.CancellationToken) };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    [NeedsFeature(Switches.Medicines)]
    public override async Task<UpdateDoseResponse> UpdateDose(UpdateDoseRequest request, ServerCallContext context)
    {
        var dose = request.Dose ?? new();
        var known = await IsMedicineAsync(dose.MedicineId, context.CancellationToken);
        return new()
        {
            // In turn with those being given, as they're counted together.
            Dose = await ToContractAsync(await turns.TakeAsync("doses", async () =>
            {
                if (request.OnlyIfDue) await DueAsync(dose, known, context.CancellationToken);
                return await records.UpdateAsync<MedicationDose>(dose.Id, dose.UpdateTime, What, Any, row =>
                {
                var problems = new Problems();
                var time = problems.Time(dose.Time, "time", records.Now, required: true);
                var notes = problems.Notes(dose.Notes, row.Notes, 500);
                problems.Unless(known || dose.MedicineId == row.MedicineId, "medicine_id", "Choose a medicine.");
                problems.ThrowIfAny();
                (row.MedicineId, row.AdministeredAt, row.Notes) = (dose.MedicineId, time, notes);
                }, context.CancellationToken);
            }, context.CancellationToken), context.CancellationToken),
        };
    }

    /// <summary>Whether it would be all right then, if it's moved or of another medicine. What isn't changed isn't asked about again.</summary>
    private async Task DueAsync(Dose dose, bool known, CancellationToken ct)
    {
        var was = await records.GetAsync<MedicationDose>(dose.Id, What, Any, ct);
        var (at, another) = (dose.Time?.ToDateTime() ?? was.AdministeredAt, dose.MedicineId != was.MedicineId);
        if (at == was.AdministeredAt && !another) return;
        var problems = new Problems();
        problems.Unless(!another || !known || await IsSaidAsync(dose.MedicineId, ct), "only_if_due", "Nobody has said this child has that medicine.");
        problems.Unless(await medicines.GetClashAsync(dose.MedicineId, at, was.Id) is null, "only_if_due", "It's too soon, or more than the most.");
        problems.ThrowIfAny();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    [NeedsFeature(Switches.Medicines)]
    public override async Task<DeleteDoseResponse> DeleteDose(DeleteDoseRequest request, ServerCallContext context)
    {
        await records.GetAsync<MedicationDose>(request.Id, What, Any, context.CancellationToken);
        await medicines.DeleteDoseAsync(request.Id);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    [NeedsFeature(Switches.Medicines)]
    public override async Task<RestoreDoseResponse> RestoreDose(RestoreDoseRequest request, ServerCallContext context)
    {
        await records.GetAsync<MedicationDose>(request.Id, What, Any, context.CancellationToken, evenDeleted: true);
        await medicines.RestoreDoseAsync(request.Id);
        return new() { Dose = await ToContractAsync(await records.GetAsync<MedicationDose>(request.Id, What, Any, context.CancellationToken), context.CancellationToken) };
    }

    private static bool Any(MedicationDose _) => true;

    /// <summary>Whether anyone has said this child has it. What was given is recorded all the same.</summary>
    private async Task<bool> IsSaidAsync(int id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.MedicinesForBabies.AnyAsync(f => f.MedicineId == id, ct);
    }

    private async Task<bool> IsMedicineAsync(int id, CancellationToken ct, bool evenDeleted = false)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await (evenDeleted ? db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]) : db.Medicines).AnyAsync(m => m.Id == id, ct);
    }

    /// <summary>Deleted medicines too: a dose still says what it was.</summary>
    private async Task<Dictionary<int, string>> NamesAsync(IEnumerable<MedicationDose> doses, CancellationToken ct)
    {
        var ids = doses.Select(d => d.MedicineId).Distinct().ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Name, ct);
    }

    private async Task<Dose> ToContractAsync(MedicationDose dose, CancellationToken ct) => ToContract(dose, await NamesAsync([dose], ct));

    private static Dose ToContract(MedicationDose d, Dictionary<int, string> names) => new()
    {
        Id = d.Id, MedicineId = d.MedicineId, MedicineName = names.GetValueOrDefault(d.MedicineId, ""), Time = d.AdministeredAt.ToTimestamp(), Notes = d.Notes ?? "",
        UpdateTime = Records.Version(d).ToTimestamp(), ClientId = d.ClientId?.ToString() ?? "", Deleted = d.IsDeleted,
    };
}
