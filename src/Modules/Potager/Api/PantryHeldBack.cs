using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Links;
using Potager.Rules;

namespace Potager.Api;

/// <summary>Takes "Ready to pick" off what's in Mise's pantry when a spray is in the way of it.</summary>
public sealed class PantryHeldBack(PotagerDbContext db, GardenClock clock, Sprayings sprayings, MisePantry pantry, ISettings settings, ILogger<PantryHeldBack> log)
{
    /// <summary>For all of it, however many plants: a phone gives a save eight seconds in all.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);

    /// <summary>What Mise was told is ready, or may have been: its answer can be lost after it's saved there.</summary>
    public static IQueryable<HarvestEntity> Told(PotagerDbContext db) => db.Harvests.AsNoTracking().Where(h => h.InPantryAt != null || h.PantryWanted);

    /// <summary>What was sprayed is saved by now, so whoever asked may have gone. What Mise doesn't answer about stays told, and the spray says it may still be listed.</summary>
    /// <param name="user">Mise is asked as them.</param>
    /// <param name="only">One plant, when that's all that changed.</param>
    public async Task TellAsync(ClaimsPrincipal user, Guid? only = null)
    {
        using var limit = new CancellationTokenSource(Limit);
        var ct = limit.Token;
        try
        {
            if (await pantry.StateAsync(user, ct) != Pantry.Ready) return;
            var now = await sprayings.NowAsync(ct);
            // With those that might be put there this moment: they're waited for below.
            var lately = clock.Today.AddDays(-settings.Get(GardenSettings.ToPantryWithin));
            Guid[] plants = [.. (await db.Harvests.AsNoTracking().Where(h => (only == null || h.PlantId == only) && (h.InPantryAt != null || h.PantryWanted || h.PickedOn >= lately)).ToListAsync(ct)).Where(now.Withheld).Select(h => h.PlantId).Distinct().Order()];
            if (plants.Length == 0) return;

            await using var held = await db.Database.BeginTransactionAsync(ct);
            foreach (var plant in plants) await HarvestGrpcService.AloneAsync(db, plant, ct);
            var told = (await Told(db).Include(h => h.Plant).Where(h => plants.Contains(h.PlantId)).ToListAsync(ct)).GroupBy(h => h.PlantId).Where(p => p.Any(now.Withheld)).ToList();
            if (told.Count == 0 || await pantry.ItemsAsync(ct) is not { } items) return;
            foreach (var its in told)
            {
                if (!await OneAsync(its.Key, [.. its], items, now, ct)) break;
            }

            await held.CommitAsync(CancellationToken.None);
        }
        catch (Exception ex) when (limit.IsCancellationRequested)
        {
            log.LogWarning(ex, "Mise took too long over what can't be picked.");
        }
    }

    /// <summary>False when Mise didn't answer, so the rest aren't asked about.</summary>
    private async Task<bool> OneAsync(Guid plant, List<HarvestEntity> told, IReadOnlyList<PantryItem> items, SpraysNow now, CancellationToken ct)
    {
        var item = MisePantry.Find(items, told[0].Plant.Name);
        var ours = item?.Note is { Length: > 0 } note && (await HarvestGrpcService.OursAsync(db, plant, CancellationToken.None)).Contains(note);
        // Ready by someone's own note: that's theirs, and it may still be listed.
        if (item is { InSeason: true } && !ours) return true;
        var off = false;
        if (item is { InSeason: true })
        {
            // Its note says which harvest it's from. One that's since been removed says nothing, and the last there is does.
            var from = told.Where(h => HarvestRules.PantryNote(h.PickedOn, h.Amount, (Measure)h.Unit) == item.Note).DefaultIfEmpty(told.OrderBy(h => h.PickedOn).ThenBy(h => h.InPantryAt).Last());
            off = from.Any(now.Withheld);
            if (off && !await pantry.NotReadyAsync(item, ct)) return false;
        }

        // Known as ours by its note from now on, once no harvest waits with it.
        if (ours) await db.Plants.Where(p => p.Id == plant).ExecuteUpdateAsync(s => s.SetProperty(p => p.PantryNote, item!.Note), CancellationToken.None);
        Guid[] over = [.. told.Where(now.Withheld).Select(h => h.Id)];
        await db.Harvests.Where(h => over.Contains(h.Id)).ExecuteUpdateAsync(s => s.SetProperty(h => h.PantryWanted, false).SetProperty(h => h.InPantryAt, (DateTimeOffset?)null), CancellationToken.None);
        // From something that wasn't sprayed, it isn't in the pantry any more, and can be put there again.
        if (off) await db.Harvests.Where(h => h.PlantId == plant && h.InPantryAt != null).ExecuteUpdateAsync(s => s.SetProperty(h => h.InPantryAt, (DateTimeOffset?)null), CancellationToken.None);
        return true;
    }
}
