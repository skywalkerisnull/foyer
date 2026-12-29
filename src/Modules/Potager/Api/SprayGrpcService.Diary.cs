using System.Globalization;
using System.Security.Claims;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Notifications;
using Potager.Rules;

namespace Potager.Api;

/// <summary>What was sprayed, what it says of picking, and who's waiting for a good time.</summary>
public sealed partial class SprayGrpcService
{
    private const string Gone = "It's been removed. Choose another.";

    public override async Task<ListSpraysResponse> ListSprays(ListSpraysRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var since = clock.Now.AddYears(-2);
        var asked = Whole().Where(s => s.SprayedAt >= since || s.WithholdingDays == null);
        if (request.BedId.Length > 0)
        {
            var bed = Rpc.Id(request.BedId, "Bed");
            asked = asked.Where(s => s.Beds.Any(b => b.BedId == bed) || s.Plantings.Any(p => p.Planting.BedId == bed));
        }

        var found = await asked.OrderByDescending(s => s.SprayedAt).ThenByDescending(s => s.Id).ToListAsync(ct);
        return new() { Sprays = { await ToContractAsync(found, context) }, NoPicking = { await NoPickingAsync(ct) } };
    }

    [Authorize(Policy = PotagerPolicies.Spray)]
    public override async Task<RecordSprayResponse> RecordSpray(RecordSprayRequest request, ServerCallContext context)
    {
        var (said, user, ct) = (request.Spray ?? new(), context.User(), context.CancellationToken);
        var problems = new Problems();
        var id = Guid.CreateVersion7();
        problems.Check(said.Id.Length == 0 || (Guid.TryParse(said.Id, out id) && id != Guid.Empty), "id", "That isn't an id.");
        var at = Moment(said.SprayedAt, problems);
        var note = problems.Text(said.Note, "note", 500);
        problems.Throw();
        if (await db.Sprays.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is { } before) return await AgainAsync(before, said, note, context);

        // The product, then the beds: whatever's being planted in one either is seen here, or waits and finds this.
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var product = Guid.TryParse(said.ProductId, out var productId) ? await HeldAsync(productId, ct) : null;
        problems.Check(product is { PutAway: false }, "product_id", said.ProductId.Length == 0 ? "Choose what you sprayed." : Gone);
        var (bedIds, plantingIds) = (Ids(said.BedIds, "bed_ids"), Ids(said.PlantingIds, "planting_ids"));
        problems.Check(bedIds.Length + plantingIds.Length > 0, "bed_ids", "Choose what was sprayed.");
        var beds = await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = ANY({bedIds}) ORDER BY id FOR UPDATE").AsNoTracking().ToListAsync(ct);
        problems.Check(beds.Count == bedIds.Length, "bed_ids", "One of those has been removed. Choose again.");
        var on = clock.DayOf(at);
        var plantings = await db.Plantings.AsNoTracking().Include(p => p.Plant).Where(p => plantingIds.Contains(p.Id) || (p.BedId != null && bedIds.Contains(p.BedId.Value) && p.StartedOn <= on && (p.FinishedOn == null || p.FinishedOn >= on))).ToListAsync(ct);
        problems.Check(plantingIds.All(p => plantings.Any(x => x.Id == p)), "planting_ids", "One of those has been removed. Choose again.");
        if (plantings.FirstOrDefault(p => p.StartedOn > on || p.FinishedOn < on) is { } absent) problems.Add("planting_ids", $"{absent.Plant.Name} wasn't in the ground that day.");
        var days = said.HasWithholdingDays ? Days(problems, said.WithholdingDays) : null;
        problems.Check(!(said.HasWithholdingDays && request.LabelDoesntSay), "withholding_days", "Give the days, or say that the label doesn't: not both.");
        if (product is { WithholdingDays: { } its }) problems.Check(!request.LabelDoesntSay && (!said.HasWithholdingDays || days == its), "withholding_days", $"{product.Name} has {its} {(its == 1 ? "day" : "days")} before picking. If its label says otherwise, change that first.");
        else problems.Check(said.HasWithholdingDays || request.LabelDoesntSay, "withholding_days", "Give the days before picking from the label, or say that it doesn't give any.");
        problems.Throw();

        if (product!.WithholdingDays is null && days is not null)
        {
            (product.WithholdingDays, product.UpdatedAt) = (days, MapPlaces.After(product.UpdatedAt, clock.Now));
            await db.SaveChangesAsync(ct);
            await FillInAsync(product, ct);
        }

        var spray = new SprayEntity { Id = id, ProductId = product.Id, SprayedAt = at, WithholdingDays = product.WithholdingDays, Note = note, SprayedBy = await gardeners.WhoAsync(user, ct), RecordedAt = clock.Now };
        spray.Beds.AddRange(bedIds.Select(b => new SprayBedEntity { BedId = b }));
        spray.Plantings.AddRange(plantings.Select(p => new SprayPlantingEntity { PlantingId = p.Id }));
        db.Sprays.Add(spray);
        var who = Subject(user);
        // What was waited for is done, whoever was waiting. "Anything" is only what they were waiting for themselves.
        await db.SprayWaits.Where(w => w.ProductId == product.Id || (w.ProductId == null && w.Subject == who)).ExecuteDeleteAsync(ct);
        try
        {
            await db.SaveChangesAsync(ct);
            await held.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            await held.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await AgainAsync(await db.Sprays.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw Rpc.NotFound("Spray"), said, note, context);
        }

        await notifier.WithdrawAsync(PotagerModule.Id, SprayNotices.AboutOf(product.Id), ct: CancellationToken.None);
        // "Ready to pick" isn't so any more.
        var now = await sprayings.NowAsync(CancellationToken.None);
        foreach (var p in plantings.Where(p => now.Of(p)?.Until is not null)) await notifier.WithdrawAsync(PotagerModule.Id, ReadyNotices.About(p.Id.ToString()), ct: CancellationToken.None);
        return new() { Spray = await OneAsync(id, context) };

        Guid[] Ids(IEnumerable<string> given, string field)
        {
            var all = given.Select(g => Guid.TryParse(g, out var one) ? one : Guid.Empty).Distinct().ToArray();
            problems.Check(!all.Contains(Guid.Empty), field, "One of those has been removed. Choose again.");
            return [.. all.Where(a => a != Guid.Empty)];
        }
    }

    [Authorize(Policy = PotagerPolicies.Spray)]
    public override async Task<DeleteSprayResponse> DeleteSpray(DeleteSprayRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Spray");
        if (await db.Sprays.Where(s => s.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Spray");
        await db.JobTicks.Where(t => t.About == id).ExecuteDeleteAsync(context.CancellationToken);
        return new();
    }

    [Authorize(Policy = PotagerPolicies.Spray)]
    public override async Task<AskForSprayWindowResponse> AskForSprayWindow(AskForSprayWindowRequest request, ServerCallContext context)
    {
        var (ct, who) = (context.CancellationToken, Subject(context.User()));
        Guid? product = request.ProductId.Length == 0 ? null : Rpc.Id(request.ProductId, "Product");
        if (product is not null && !await db.SprayProducts.AnyAsync(p => p.Id == product && !p.PutAway, ct)) throw Rpc.NotFound("Product");
        var until = Revisions.At(clock.Now + SprayNotices.WaitsFor);
        await db.Database.ExecuteSqlAsync($"INSERT INTO potager.spray_waits (id, product_id, subject, until) VALUES ({Guid.CreateVersion7()}, {product}, {who}, {until}) ON CONFLICT (subject, product_id) DO UPDATE SET until = EXCLUDED.until", ct);
        return new() { Wait = (await WaitsAsync(context.User(), ct)).First(w => w.ProductId == (product?.ToString() ?? "")) };
    }

    [Authorize(Policy = PotagerPolicies.Spray)]
    public override async Task<StopAskingForSprayWindowResponse> StopAskingForSprayWindow(StopAskingForSprayWindowRequest request, ServerCallContext context)
    {
        var (id, who) = (Rpc.Id(request.Id, "Wait"), Subject(context.User()));
        if (await db.SprayWaits.Where(w => w.Id == id && w.Subject == who).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Wait");
        return new();
    }

    private async Task<List<SprayWait>> WaitsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var (who, now) = (Subject(user), clock.Now);
        return [.. (await db.SprayWaits.AsNoTracking().Include(w => w.Product).Where(w => w.Subject == who && w.Until > now).ToListAsync(ct)).OrderBy(w => w.Product?.NameKey ?? "", StringComparer.Ordinal)
            .Select(w => new SprayWait { Id = w.Id.ToString(), ProductId = w.ProductId?.ToString() ?? "", ProductName = w.Product?.Name ?? "", Until = Iso(w.Until) })];
    }

    private static string Subject(ClaimsPrincipal user) => user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

    private async Task<SprayProductEntity?> HeldAsync(Guid id, CancellationToken ct) => await db.SprayProducts.FromSql($"SELECT * FROM potager.spray_products WHERE id = {id} FOR UPDATE").FirstOrDefaultAsync(ct);

    /// <summary>Sprays whose days nobody knew take them once they're said. One that had them keeps its own.</summary>
    private async Task FillInAsync(SprayProductEntity product, CancellationToken ct)
    {
        if (product.WithholdingDays is { } days) await db.Sprays.Where(s => s.ProductId == product.Id && s.WithholdingDays == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.WithholdingDays, days), ct);
    }

    /// <summary>None is an answer, so zero is kept.</summary>
    private static short? Days(Problems problems, int days)
    {
        problems.Check(days is >= 0 and <= 365, "withholding_days", "Between 0 and 365, or leave it empty.");
        return days is >= 0 and <= 365 ? (short)days : null;
    }

    private DateTimeOffset Moment(string said, Problems problems)
    {
        if (said.Length == 0) return Revisions.At(clock.Now);
        if (!DateTimeOffset.TryParse(said, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
        {
            problems.Add("sprayed_at", "Give a day and a time.");
            return clock.Now;
        }

        problems.Check(at <= clock.Now.AddMinutes(1), "sprayed_at", "That time hasn't come yet.");
        problems.Check(at > clock.Now.AddYears(-2), "sprayed_at", "No more than two years ago.");
        return Revisions.At(at);
    }

    /// <summary>The same spray, sent before. Anything else under its id is refused rather than lost.</summary>
    private async Task<RecordSprayResponse> AgainAsync(SprayEntity before, Spray said, string note, ServerCallContext context)
    {
        if (said.ProductId != before.ProductId.ToString() || note != before.Note || before.SprayedBy != await gardeners.WhoAsync(context.User(), context.CancellationToken)) Problems.Throw("id", "That one's already saved. Save again to record this as well.");
        return new() { Spray = await OneAsync(before.Id, context) };
    }

    private IQueryable<SprayEntity> Whole() => db.Sprays.AsNoTracking().AsSplitQuery().Include(s => s.Product).Include(s => s.Beds).ThenInclude(b => b.Bed).Include(s => s.Plantings).ThenInclude(p => p.Planting.Plant).Include(s => s.Plantings).ThenInclude(p => p.Planting.Bed);

    private async Task<Spray> OneAsync(Guid id, ServerCallContext context) => (await ToContractAsync(await Whole().Where(s => s.Id == id).ToListAsync(context.CancellationToken), context)).FirstOrDefault() ?? throw Rpc.NotFound("Spray");

    private async Task<IReadOnlyList<Spray>> ToContractAsync(IReadOnlyList<SprayEntity> sprays, ServerCallContext context)
    {
        var (user, ct, today) = (context.User(), context.CancellationToken, clock.Today);
        var (everyone, areas, now, may) = (await gardeners.EveryoneAsync(ct), await AreaNames.ReadAsync(db, ct), await sprayings.NowAsync(ct), user.May(PotagerPolicies.Spray));
        var told = await db.Harvests.Where(h => h.InPantryAt != null).Select(h => h.PlantId).Distinct().ToListAsync(ct);
        // Only asked when there's something it might still say.
        var listed = told.Count > 0 && sprays.Any(s => Holding(s).Any(p => told.Contains(p.PlantId))) && await pantry.StateAsync(user, ct) != Pantry.Unspecified;
        return [.. sprays.Select(s =>
        {
            var names = Holding(s).Where(p => told.Contains(p.PlantId)).Select(p => p.Plant.Name).Distinct().Order(StringComparer.CurrentCulture).ToList();
            var its = new Spray
            {
                Id = s.Id.ToString(), ProductId = s.ProductId.ToString(), ProductName = s.Product.Name, SprayedAt = Iso(s.SprayedAt), Note = s.Note, SprayedBy = everyone.Find(s.SprayedBy)?.Name ?? "", MayDelete = may,
                BedIds = { s.Beds.Select(b => b.BedId.ToString()) }, PlantingIds = { s.Plantings.Select(p => p.PlantingId.ToString()) }, Where = Where(s),
                NoPicking = Mine(s)?.Says(today) ?? "", PantryNote = listed && names.Count > 0 ? $"Mise may still list {JobRules.List([.. names.Select(n => JobRules.Name(n))])} as ready in the garden." : "",
            };
            if (s.WithholdingDays is { } days) its.WithholdingDays = days;
            return its;
        })];

        IEnumerable<PlantingEntity> Holding(SprayEntity s) => s.Plantings.Select(p => p.Planting).Where(p => p.FinishedOn is null && now.ByPlanting[p.Id].Any(x => x.SprayId == s.Id && Withholding.On(today, [x]) is not null));
        Held? Mine(SprayEntity s) => Withholding.On(today, s.Plantings.Where(p => p.Planting.FinishedOn is null).SelectMany(p => now.ByPlanting[p.PlantingId]).Concat(s.Beds.SelectMany(b => now.Trees[b.BedId])).Where(x => x.SprayId == s.Id));
        // By bed, and whatever was sprayed by itself.
        string Where(SprayEntity s) => string.Join(", ", s.Beds.Count > 0
            ? s.Beds.Select(b => JobRules.In(b.Bed.Name, areas.Of(b.Bed))).Order(StringComparer.CurrentCulture)
            : s.Plantings.Select(p => p.Planting.Bed is { } bed ? $"{p.Planting.Plant.Name} in {JobRules.In(bed.Name, areas.Of(bed))}" : p.Planting.Plant.Name).Order(StringComparer.CurrentCulture));
    }

    private async Task<IReadOnlyList<NoPicking>> NoPickingAsync(CancellationToken ct)
    {
        var (now, today, areas) = (await sprayings.NowAsync(ct), clock.Today, await AreaNames.ReadAsync(db, ct));
        Guid[] plantings = [.. now.ByPlanting.Select(p => p.Key)], trees = [.. now.Trees.Select(t => t.Key)];
        var growing = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Where(p => p.FinishedOn == null && plantings.Contains(p.Id)).ToListAsync(ct))
            .Select(p => (Planting: p.Id.ToString(), Bed: p.BedId?.ToString() ?? "", Name: p.Bed is null ? p.Plant.Name : $"{p.Plant.Name}, {JobRules.In(p.Bed.Name, areas.Of(p.Bed))}", Held: now.Of(p)));
        var bare = (await db.Beds.AsNoTracking().Where(b => trees.Contains(b.Id)).ToListAsync(ct)).Select(b => (Planting: "", Bed: b.Id.ToString(), Name: JobRules.In(b.Name, areas.Of(b)), Held: Withholding.On(today, now.Trees[b.Id])));
        return [.. growing.Concat(bare).Where(h => h.Held is not null).OrderBy(h => h.Held!.Until ?? DateOnly.MaxValue).ThenBy(h => h.Name, StringComparer.CurrentCulture)
            .Select(h => new NoPicking { PlantingId = h.Planting, BedId = h.Bed, Name = h.Name, Until = h.Held!.Until.Day(), Says = h.Held.Says(today), AskProductId = h.Held.Unsaid?.ProductId.ToString() ?? "" })];
    }
}
