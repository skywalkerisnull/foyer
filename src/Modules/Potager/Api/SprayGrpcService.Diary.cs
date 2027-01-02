using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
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
    private const string Gone = "It's been removed. Choose another.", Lost = "Something else that was sprayed has been removed since.";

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

        if (request.GroundId.Length > 0)
        {
            var ground = Rpc.Id(request.GroundId, "Ground");
            asked = asked.Where(s => s.Grounds.Any(g => g.GroundId == ground));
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
        // Refused, it would hide a warning: someone did spray (docs/adr/0012).
        if (!request.Waited && !features.On(Switches.Spraying)) throw Rpc.Off(Switches.Spraying);

        // The product, then the beds: whatever's being planted in one either is seen here, or waits and finds this.
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var product = Guid.TryParse(said.ProductId, out var productId) ? await HeldAsync(productId, ct) : null;
        problems.Check(product is { PutAway: false }, "product_id", said.ProductId.Length == 0 ? "Choose what you sprayed." : Gone);
        var (bedIds, plantingIds, groundIds) = (Ids(said.BedIds, "bed_ids"), Ids(said.PlantingIds, "planting_ids"), Ids(said.GroundIds, "ground_ids"));
        problems.Check(bedIds.Length + plantingIds.Length + groundIds.Length > 0, "bed_ids", "Choose what was sprayed.");
        var grounds = await db.Grounds.Where(g => groundIds.Contains(g.Id)).OrderBy(g => g.Id).ForShare().AsNoTracking().ToListAsync(ct);
        problems.Check(grounds.Count == groundIds.Length || request.PassOverRemoved, "ground_ids", "One of those has been removed. Choose again.");
        var beds = await db.Beds.Where(b => bedIds.Contains(b.Id)).OrderBy(b => b.Id).ForUpdate().AsNoTracking().ToListAsync(ct);
        problems.Check(beds.Count == bedIds.Length || request.PassOverRemoved, "bed_ids", "One of those has been removed. Choose again.");
        var on = clock.DayOf(at);
        var plantings = await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Moves).AsSingleQuery()
            .Where(p => plantingIds.Contains(p.Id) || (p.BedId != null && bedIds.Contains(p.BedId.Value)) || p.Moves.Any(m => m.FromBedId != null && bedIds.Contains(m.FromBedId.Value))).ToListAsync(ct);
        // By where it was that day, which isn't always where it is.
        plantings = [.. plantings.Where(p => plantingIds.Contains(p.Id) || sprayings.WasIn(p, bedIds, on))];
        problems.Check(plantingIds.All(p => plantings.Any(x => x.Id == p)) || request.PassOverRemoved, "planting_ids", "One of those has been removed. Choose again.");
        if (request.PassOverRemoved && (beds.Count < bedIds.Length || grounds.Count < groundIds.Length || !plantingIds.All(p => plantings.Any(x => x.Id == p))))
        {
            // What was moved out of a bed that's gone has been found by now.
            bedIds = [.. beds.Select(b => b.Id)];
            problems.Check(beds.Count + plantings.Count + grounds.Count > 0, "bed_ids", "What was sprayed has been removed. Choose again.");
            if (note.Length + Lost.Length < 500) note = $"{note} {Lost}".Trim();
        }

        if (plantings.FirstOrDefault(p => p.StartedOn > on || p.FinishedOn < on) is { } absent) problems.Add("planting_ids", $"{absent.Plant.Name} wasn't in the ground that day.");
        var days = said.HasWithholdingDays ? Days(problems, said.WithholdingDays) : null;
        problems.Check(!(said.HasWithholdingDays && request.LabelDoesntSay), "withholding_days", "Give the days, or say that the label doesn't: not both.");
        if (product is { WithholdingDays: { } its }) problems.Check(!request.LabelDoesntSay && (!said.HasWithholdingDays || days == its), "withholding_days", $"{product.Name} has {its} {(its == 1 ? "day" : "days")} before picking. If its label says otherwise, change that first.");
        // Nothing's picked from a lawn.
        else if (product is not null && bedIds.Length + plantingIds.Length > 0) problems.Check(said.HasWithholdingDays || request.LabelDoesntSay, "withholding_days", "Give the days before picking from the label, or say that it doesn't give any.");
        problems.Throw();

        if (product!.WithholdingDays is null && days is not null)
        {
            (product.WithholdingDays, product.UpdatedAt) = (days, MapPlaces.After(product.UpdatedAt, clock.Now));
            await db.SaveChangesAsync(ct);
            await DaysSaidAsync(product, ct);
        }

        var spray = new SprayEntity { Id = id, ProductId = product.Id, SprayedAt = at, WithholdingDays = product.WithholdingDays, Note = note, SprayedBy = await gardeners.WhoAsync(user, ct), RecordedAt = clock.Now, KeepOffHours = product.KeepOffHours, KeepOffUntilDry = product.KeepOffUntilDry };
        spray.Beds.AddRange(beds.Select(b => new SprayBedEntity { BedId = b.Id, Tree = b.Kind == (short)BedKind.Tree }));
        spray.Plantings.AddRange(plantings.Select(p => new SprayPlantingEntity { PlantingId = p.Id }));
        spray.Grounds.AddRange(grounds.Select(g => new SprayGroundEntity { GroundId = g.Id }));
        db.Sprays.Add(spray);
        // The chore it was, unless that's gone, or is for something else now.
        var chore = Guid.TryParse(request.ChoreId, out var choreId) ? await db.Chores.Where(c => c.Id == choreId && c.Kind == (short)ChoreKind.Spray).ForUpdate().FirstOrDefaultAsync(ct) : null;
        if (chore is not null && await chores.RecordAsync(chore, on, skipped: false, spray.SprayedBy, ct) is { } finished) (finished.SprayId, finished.PersonId) = (spray.Id, spray.SprayedBy);
        var mine = Mine(spray.SprayedBy, user);
        // What was waited for is done, whoever was waiting. "Anything" is only what they were waiting for themselves.
        await db.SprayWaits.Where(w => w.ProductId == product.Id).ExecuteDeleteAsync(ct);
        await mine.Where(w => w.ProductId == null).ExecuteDeleteAsync(ct);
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

        if (chore is not null) await chores.WithdrawAsync(chore.Id);
        await notifier.WithdrawAsync(PotagerModule.Id, SprayNotices.AboutOf(product.Id), ct: CancellationToken.None);
        // "Ready to pick" isn't so any more.
        await NotReadyAsync(product.Id, user);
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
    [NeedsFeature(Switches.Spraying)]
    public override async Task<AskForSprayWindowResponse> AskForSprayWindow(AskForSprayWindowRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        Guid? product = request.ProductId.Length == 0 ? null : Rpc.Id(request.ProductId, "Product");
        if (product is not null && !await db.SprayProducts.AnyAsync(p => p.Id == product && !p.PutAway, ct)) throw Rpc.NotFound("Product");
        var until = Revisions.At(clock.Now.AddDays(settings.Get(GardenSettings.SprayWaits)));
        var (person, subject) = (await gardeners.WhoAsync(context.User(), ct), Subject(context.User()));
        if (person is { } me) await signIns.BeforeWritingAsync(subject, me, ct);
        // They may have asked by a sign-in they had before.
        if (await Mine(person, context.User()).Where(w => w.ProductId == product).ExecuteUpdateAsync(s => s.SetProperty(w => w.Until, until), ct) == 0)
            await db.UpsertAsync(new SprayWaitEntity { Id = Guid.CreateVersion7(), ProductId = product, PersonId = person, Subject = subject, Until = until }, ct, on: w => new { w.Subject, w.ProductId }, change: w => new { w.PersonId, w.Until });
        return new() { Wait = (await WaitsAsync(context.User(), ct)).First(w => w.ProductId == (product?.ToString() ?? "")) };
    }

    [Authorize(Policy = PotagerPolicies.Spray)]
    public override async Task<StopAskingForSprayWindowResponse> StopAskingForSprayWindow(StopAskingForSprayWindowRequest request, ServerCallContext context)
    {
        var (id, ct) = (Rpc.Id(request.Id, "Wait"), context.CancellationToken);
        var mine = Mine(await gardeners.WhoAsync(context.User(), ct), context.User());
        if (await mine.FirstOrDefaultAsync(w => w.Id == id, ct) is not { } wait) throw Rpc.NotFound("Wait");
        await mine.Where(w => w.ProductId == wait.ProductId).ExecuteDeleteAsync(ct);
        return new();
    }

    private async Task<List<SprayWait>> WaitsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var now = clock.Now;
        return [.. (await Mine(await gardeners.WhoAsync(user, ct), user).Include(w => w.Product).Where(w => w.Until > now).OrderBy(w => w.Id).ToListAsync(ct)).DistinctBy(w => w.ProductId).OrderBy(w => w.Product?.NameKey ?? "", StringComparer.Ordinal)
            .Select(w => new SprayWait { Id = w.Id.ToString(), ProductId = w.ProductId?.ToString() ?? "", ProductName = w.Product?.Name ?? "", Until = Iso(w.Until) })];
    }

    /// <summary>What they're waiting for, and what their sign-in asked before Foyer knew whose it was, or in the version before.</summary>
    private IQueryable<SprayWaitEntity> Mine(Guid? person, ClaimsPrincipal user)
    {
        var (waits, subject) = (db.SprayWaits.AsNoTracking(), Subject(user));
        return waits.Where(w => (person != null && w.PersonId == person) || (w.PersonId == null && w.Subject == subject));
    }

    private static string Subject(ClaimsPrincipal user) => user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

    private async Task<SprayProductEntity?> HeldAsync(Guid id, CancellationToken ct) => await db.SprayProducts.Where(p => p.Id == id).ForUpdate().FirstOrDefaultAsync(ct);

    /// <summary>
    /// Sprays whose days nobody knew take them once they're said. One that had others keeps them, but while either would still hold something back it's asked whether they were wrong before too, and the longer is gone by until that's
    /// answered. Call it with the product's row held.
    /// </summary>
    private async Task DaysSaidAsync(SprayProductEntity product, CancellationToken ct)
    {
        if (product.WithholdingDays is not { } days)
        {
            // Its label doesn't say after all. The longest one can is what it might matter for.
            foreach (var s in await db.Sprays.Where(s => s.ProductId == product.Id && s.WithholdingDays != null && (s.Beds.Any() || s.Plantings.Any())).ToListAsync(ct)) (s.AskedDays, s.AskedToCheck) = (null, clock.Today < Withholding.Clear(clock.DayOf(s.SprayedAt), 365));
            await db.SaveChangesAsync(ct);
            return;
        }

        await db.Sprays.Where(s => s.ProductId == product.Id && s.WithholdingDays == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.WithholdingDays, days), ct);
        foreach (var s in await db.Sprays.Where(s => s.ProductId == product.Id && (s.Beds.Any() || s.Plantings.Any())).ToListAsync(ct))
        {
            s.AskedToCheck = false;
            s.AskedDays = s.WithholdingDays != days && clock.Today < Withholding.Clear(clock.DayOf(s.SprayedAt), Math.Max(s.WithholdingDays!.Value, days)) ? days : null;
        }

        await db.SaveChangesAsync(ct);
    }

    [Authorize(Policy = PotagerPolicies.Spray)]
    public override async Task<CorrectSprayDaysResponse> CorrectSprayDays(CorrectSprayDaysRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = Rpc.Id(request.ProductId, "Product");
        Guid[] sprays = [.. request.SprayIds.Select(s => Rpc.Id(s, "Spray")).Distinct()];
        var problems = new Problems();
        problems.Check(sprays.Length > 0, "spray_ids", "Say which sprays.");
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var product = await HeldAsync(id, ct) ?? throw Rpc.NotFound("Product");
        // It was asked about these days, and yes to others isn't yes to these.
        problems.Check(product.WithholdingDays == (request.HasWithholdingDays ? request.WithholdingDays : null), "withholding_days", "The days have been changed since. Look again.");
        problems.Throw();
        foreach (var s in await db.Sprays.Where(s => s.ProductId == id && sprays.Contains(s.Id)).ToListAsync(ct))
        {
            if (request.WereWrong) s.WithholdingDays = product.WithholdingDays;
            (s.AskedDays, s.AskedToCheck) = (null, false);
        }

        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
        await NotReadyAsync(id, context.User());
        return new();
    }

    /// <summary>"Ready to pick" isn't so any more of what this one's on, when the label says to wait or to look first.</summary>
    private async Task NotReadyAsync(Guid product, ClaimsPrincipal user)
    {
        var now = await sprayings.NowAsync(CancellationToken.None);
        foreach (var p in now.ByPlanting.Where(p => p.Any(s => s.ProductId == product) && Withholding.On(now.Today, p) is not null)) await notifier.WithdrawAsync(PotagerModule.Id, ReadyNotices.About(p.Key.ToString()), ct: CancellationToken.None);
        await heldBack.TellAsync(user);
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

        // Without one it's a guess, and ten hours out is another day.
        if (!Offset().IsMatch(said))
        {
            problems.Add("sprayed_at", "Give the time with its offset from UTC, or in UTC with a Z.");
            return clock.Now;
        }

        problems.Check(at <= clock.Now.AddMinutes(1), "sprayed_at", "That time hasn't come yet.");
        problems.Check(at > clock.Now.AddYears(-2), "sprayed_at", "No more than two years ago.");
        return Revisions.At(at);
    }

    /// <summary>The same spray, sent before. Anything else under its id is refused rather than lost.</summary>
    private async Task<RecordSprayResponse> AgainAsync(SprayEntity before, Spray said, string note, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (beds, plantings, grounds) = (Ids(said.BedIds), Ids(said.PlantingIds), Ids(said.GroundIds));
        grounds = await db.Grounds.Where(g => grounds.Contains(g.Id)).Select(g => g.Id).ToArrayAsync(ct);
        var (itsBeds, itsPlantings) = (await db.SprayBeds.Where(b => b.SprayId == before.Id).Select(b => b.BedId).ToListAsync(ct), await db.SprayPlantings.Where(p => p.SprayId == before.Id).Select(p => p.PlantingId).ToListAsync(ct));
        // One removed since went from the spray too, and isn't another. A bed brings what was in it, so there may be more than was named.
        beds = await db.Beds.Where(b => beds.Contains(b.Id)).Select(b => b.Id).ToArrayAsync(ct);
        plantings = await db.Plantings.Where(p => plantings.Contains(p.Id)).Select(p => p.Id).ToArrayAsync(ct);
        var same = grounds.ToHashSet().SetEquals(await db.SprayGrounds.Where(g => g.SprayId == before.Id).Select(g => g.GroundId).ToListAsync(ct)) && beds.ToHashSet().SetEquals(itsBeds) && (said.BedIds.Count > 0 ? plantings.All(itsPlantings.Contains) : plantings.ToHashSet().SetEquals(itsPlantings)) && (said.SprayedAt.Length == 0 || Moment(said.SprayedAt, new()) == before.SprayedAt);
        if (!same || said.ProductId != before.ProductId.ToString() || (note != before.Note && $"{note} {Lost}".Trim() != before.Note) || before.SprayedBy != await gardeners.WhoAsync(context.User(), context.CancellationToken)) Problems.Throw("id", "That one's already saved. Save again to record this as well.");
        return new() { Spray = await OneAsync(before.Id, context) };

        static Guid[] Ids(IEnumerable<string> given) => [.. given.Select(g => Guid.TryParse(g, out var id) ? id : Guid.Empty).Distinct()];
    }

    [GeneratedRegex(@"\d:\d\d(:\d\d(\.\d+)?)?\s*(Z|[+-]\d\d(:?\d\d)?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Offset();

    private IQueryable<SprayEntity> Whole() => db.Sprays.AsNoTracking().AsSplitQuery().Include(s => s.Product).Include(s => s.Beds).ThenInclude(b => b.Bed).Include(s => s.Grounds).ThenInclude(g => g.Ground).Include(s => s.Plantings).ThenInclude(p => p.Planting.Plant).Include(s => s.Plantings).ThenInclude(p => p.Planting.Bed);

    private async Task<Spray> OneAsync(Guid id, ServerCallContext context) => (await ToContractAsync(await Whole().Where(s => s.Id == id).ToListAsync(context.CancellationToken), context)).FirstOrDefault() ?? throw Rpc.NotFound("Spray");

    private async Task<IReadOnlyList<Spray>> ToContractAsync(IReadOnlyList<SprayEntity> sprays, ServerCallContext context)
    {
        var (user, ct, today) = (context.User(), context.CancellationToken, clock.Today);
        var (everyone, areas, now, may) = (await gardeners.EveryoneAsync(ct), await AreaNames.ReadAsync(db, ct), await sprayings.NowAsync(ct), user.May(PotagerPolicies.Spray));
        var told = await PantryHeldBack.Told(db).Include(h => h.Plant).Where(h => h.Planting == null || h.Planting.FinishedOn == null).ToListAsync(ct);
        var listed = sprays.ToDictionary(s => s.Id, s => told.Where(now.Only(s.Id).Withheld).Select(h => h.Plant.Name).Distinct().Order(StringComparer.CurrentCulture).Select(n => JobRules.Name(n)).ToList());
        // Only asked when there's something it might still say.
        var asked = listed.Values.Any(n => n.Count > 0) && await pantry.StateAsync(user, ct) != Pantry.Unspecified;
        // Each spray by itself: its own page says only what it asks.
        Dictionary<Guid, IEnumerable<string>> off = [];
        foreach (var s in sprays) off[s.Id] = s.SprayedAt > clock.Now.AddHours(-KeepOff.MostHours) ? (await sprayings.KeepOffAsync(ct, s.Id)).Values.Select(o => o.Says) : [];
        return [.. sprays.Select(s =>
        {
            var its = new Spray
            {
                Id = s.Id.ToString(), ProductId = s.ProductId.ToString(), ProductName = s.Product.Name, SprayedAt = Iso(s.SprayedAt), Note = s.Note, SprayedBy = everyone.Find(s.SprayedBy)?.Name ?? "", MayDelete = may,
                BedIds = { s.Beds.Select(b => b.BedId.ToString()) }, GroundIds = { s.Grounds.Select(g => g.GroundId.ToString()) }, KeepOff = string.Join(" ", off[s.Id]), PlantingIds = { s.Plantings.Select(p => p.PlantingId.ToString()) }, Where = Where(s),
                NoPicking = Mine(s)?.Says(today) ?? "", AskedToCheck = s.AskedToCheck, Plants = { s.Plantings.Select(p => p.Planting.Plant.Name).Distinct().Order(StringComparer.CurrentCulture) }, PantryNote = asked && listed[s.Id].Count > 0 ? $"Mise may still list {JobRules.List(listed[s.Id])} as ready in the garden." : "",
            };
            if (s.WithholdingDays is { } days) its.WithholdingDays = days;
            if (s.AskedDays is { } longer) its.AskedDays = longer;
            return its;
        })];

        Held? Mine(SprayEntity s) => Withholding.On(today, s.Plantings.Where(p => p.Planting.FinishedOn is null).SelectMany(p => now.ByPlanting[p.PlantingId]).Concat(s.Beds.SelectMany(b => now.Trees.TryGetValue(b.BedId, out var tree) ? tree.Its : [])).Where(x => x.SprayId == s.Id));
        // By bed, and whatever was sprayed by itself.
        string Where(SprayEntity s) => string.Join(", ", s.Grounds.Select(g => JobRules.In(g.Ground.Name, areas.Of(g.Ground.AreaId))).Order(StringComparer.CurrentCulture).Concat(s.Beds.Count > 0
            ? s.Beds.Select(b => JobRules.In(b.Bed.Name, areas.Of(b.Bed))).Order(StringComparer.CurrentCulture)
            : s.Plantings.Select(p => p.Planting.Bed is { } bed ? $"{p.Planting.Plant.Name} in {JobRules.In(bed.Name, areas.Of(bed))}" : p.Planting.Plant.Name).Order(StringComparer.CurrentCulture)));
    }

    private async Task<IReadOnlyList<NoPicking>> NoPickingAsync(CancellationToken ct)
    {
        var (now, today, areas) = (await sprayings.NowAsync(ct), clock.Today, await AreaNames.ReadAsync(db, ct));
        Guid[] plantings = [.. now.ByPlanting.Select(p => p.Key)], trees = [.. now.Trees.Keys];
        var growing = (await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Where(p => p.FinishedOn == null && plantings.Contains(p.Id)).ToListAsync(ct))
            .Select(p => (Planting: p.Id.ToString(), Bed: p.BedId?.ToString() ?? "", Name: p.Bed is null ? p.Plant.Name : $"{p.Plant.Name}, {JobRules.In(p.Bed.Name, areas.Of(p.Bed))}", Held: now.Of(p)));
        var bare = (await db.Beds.AsNoTracking().Where(b => trees.Contains(b.Id)).ToListAsync(ct)).Select(b => (Planting: "", Bed: b.Id.ToString(), Name: JobRules.In(b.Name, areas.Of(b)), Held: Withholding.On(today, now.Trees[b.Id].Its)));
        return [.. growing.Concat(bare).Where(h => h.Held is not null).OrderBy(h => h.Held!.Until ?? DateOnly.MaxValue).ThenBy(h => h.Name, StringComparer.CurrentCulture)
            .Select(h => new NoPicking { PlantingId = h.Planting, BedId = h.Bed, Name = h.Name, Until = h.Held!.Until.Day(), Says = h.Held.Says(today), AskProductId = h.Held.Unsaid?.ProductId.ToString() ?? "" })];
    }
}
