using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
public sealed class PlantingGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, INotifier notifier, GardenConditions conditions, Supports supports, Sprayings sprayings, PantryHeldBack heldBack, IFeatures features) : PlantingService.PlantingServiceBase
{
    private const string Gone = "It's been removed. Choose another.";

    public override async Task<ListPlantingsResponse> ListPlantings(ListPlantingsRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        var (from, to) = (problems.Day(request.ReadyFrom, "ready_from"), problems.Day(request.ReadyTo, "ready_to"));
        var on = problems.Past(request.On, clock.Today);
        problems.Throw();
        var asked = db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Include(p => p.Moves).Include(p => p.Support!.Bed).AsQueryable();
        if (request.BedId.Length > 0)
        {
            var bed = Rpc.Id(request.BedId, "Bed");
            asked = asked.Where(p => p.BedId == bed);
        }

        if (request.Growing) asked = asked.Where(p => p.FinishedOn == null);
        if (on is { } day) asked = asked.InOn(day);
        if (from is not null) asked = asked.Where(p => p.ReadyOn >= from);
        if (to is not null) asked = asked.Where(p => p.ReadyOn <= to);
        var found = await asked.OrderByDescending(p => p.StartedOn).ThenByDescending(p => p.Id).ToListAsync(context.CancellationToken);
        var warnings = await BedPlots.WarningsAsync(db, found, conditions.Rest, supports, context.CancellationToken);
        var areas = await AreaNames.ReadAsync(db, context.CancellationToken);
        var sprayed = await sprayings.NowAsync(context.CancellationToken);
        return new() { Plantings = { found.Select(p => ToContract(p, clock.Today, areas, warnings[p.Id], supports.Needs(p), sprayed.Says(p))) } };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreatePlantingResponse> CreatePlanting(CreatePlantingRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Planting ?? new(), context.CancellationToken);
        var id = Guid.CreateVersion7();
        if (said.Id.Length > 0)
        {
            if (!Guid.TryParse(said.Id, out id) || id == Guid.Empty) Problems.Throw("id", "That isn't an id.");
            if (await BeforeAsync(id, said, ct) is { } before) return new() { Planting = await AnswerAsync(before, ct) };
        }

        var planting = new PlantingEntity { Id = id };
        try
        {
            if (said.PacketId.Length > 0 && !request.Waited && !features.On(Switches.Seeds)) Problems.Throw("packet_id", Switches.Says(Switches.Seeds));
            await SaveAsync(planting, said, add: true, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            planting = await BeforeAsync(id, said, ct) ?? throw Rpc.NotFound("Planting");
        }

        return new() { Planting = await HeldBackAsync(planting, await AnswerAsync(planting, ct), context) };
    }

    /// <summary>A spray it's only now known to have had is in the way of what Mise says of its plant too.</summary>
    private async Task<Planting> HeldBackAsync(PlantingEntity planting, Planting answer, ServerCallContext context)
    {
        if (answer.NoPicking.Length > 0) await heldBack.TellAsync(context.User(), planting.PlantId);
        return answer;
    }

    private async Task<Planting> AnswerAsync(PlantingEntity planting, CancellationToken ct) => ToContract(planting, clock.Today, await AreaNames.ReadAsync(db, ct), (await BedPlots.WarningsAsync(db, [planting], conditions.Rest, supports, ct))[planting.Id], supports.Needs(planting), (await sprayings.NowAsync(ct)).Says(planting));

    /// <summary>The same planting, sent before: its answer was lost, or a button was pressed twice. Anything else under its id is refused rather than lost.</summary>
    private async Task<PlantingEntity?> BeforeAsync(Guid id, Planting said, CancellationToken ct)
    {
        if (await db.Plantings.AsNoTracking().Include(p => p.Plant).Include(p => p.Bed).Include(p => p.Moves).Include(p => p.Support!.Bed).FirstOrDefaultAsync(p => p.Id == id, ct) is not { } before) return null;
        var packetGone = before.PacketId is null && Guid.TryParse(said.PacketId, out var packet) && !await db.SeedPackets.AnyAsync(p => p.Id == packet, ct);
        var supportGone = before.SupportId is null && Guid.TryParse(said.SupportId, out var support) && !await db.Supports.AnyAsync(s => s.Id == support, ct);
        var same = (said.PlantId.Length == 0 || (Guid.TryParse(said.PlantId, out var plant) && plant == before.PlantId)) && (packetGone || said.PacketId == (before.PacketId?.ToString() ?? "")) && Guid.TryParse(said.BedId, out var bed) && bed == before.BedId
            && (!said.HasSupportId || said.SupportId == (before.SupportId?.ToString() ?? "") || supportGone) && (said.StartedOn.Length == 0 || said.StartedOn == before.StartedOn.Day()) && said.Note.Trim() == before.Note
            && (said.Patch is null || before.Plot is not { } plot || said.Patch.Equals(BedPlots.ToContract(plot)));
        if (!same) Problems.Throw("id", "That one's already saved. Save again to record this as well.");
        return before;
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdatePlantingResponse> UpdatePlanting(UpdatePlantingRequest request, ServerCallContext context)
    {
        var planting = await FindAsync(request.Planting?.Id ?? "", context.CancellationToken);
        if (request.Planting!.Revision is { Length: > 0 } read && read != Revisions.Of(planting.UpdatedAt)) Problems.Throw("revision", Revisions.Changed);
        var (was, from) = (planting.ReadyOn, planting.Bed);
        await SaveAsync(planting, request.Planting, add: false, context.CancellationToken);
        var answer = await AnswerAsync(planting, context.CancellationToken);
        // A spray it's only now known to have had takes "ready to pick" back too.
        if (planting.ReadyOn != was || planting.FinishedOn is not null || answer.NoPicking.Length > 0) await WithdrawAsync(planting.Id);
        await HeldBackAsync(planting, answer, context);
        if (from is not null && planting.Bed is { } bed && bed.Id != from.Id && request.Planting.MovedOn.Length == 0 && !request.Planting.AlwaysThere)
        {
            var since = await db.PlantingMoves.Where(m => m.PlantingId == planting.Id).OrderByDescending(m => m.MovedAt).ThenByDescending(m => m.Id).Select(m => m.ArrivedOn).FirstAsync(context.CancellationToken);
            answer.MovedSays = $"Nobody said when it moved, so it counts as in both {from.Name} and {bed.Name} {(since == clock.Today ? "today" : $"from {JobRules.Day(since, clock.Today)} to today")}: what either was sprayed with holds it.";
        }

        return new() { Planting = answer };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<FinishPlantingResponse> FinishPlanting(FinishPlantingRequest request, ServerCallContext context)
    {
        var planting = await FindAsync(request.Id, context.CancellationToken);
        var hidden = request.SaveSeed && !features.On(Switches.Seeds);
        if (hidden && !request.Waited) Problems.Throw("save_seed", Switches.Says(Switches.Seeds));
        // Pressed twice, or by two people: the first said it.
        if (planting.FinishedOn is not null && !request.SaveSeed) return new() { Planting = await AnswerAsync(planting, context.CancellationToken) };
        var problems = new Problems();
        var on = problems.Day(request.FinishedOn, "finished_on") ?? clock.Today;
        if (planting.FinishedOn is not null)
        {
            problems.Check(on <= clock.Today, "finished_on", "That day hasn't come yet.");
            problems.Throw();
            await KeepSeedAsync(planting, on, context);
            return await FinishedAsync();
        }

        problems.Check(request.Outcome != Outcome.Unspecified && Enum.IsDefined(request.Outcome), "outcome", "Say how it went.");
        foreach (var (field, says) in PlantingRules.Check(planting.StartedOn, null, on, clock.Today)) problems.Add(field, says);
        planting.Note = problems.Text($"{planting.Note}\n{request.Note}", "note", 500);
        problems.Throw();
        (planting.FinishedOn, planting.Outcome, planting.UpdatedAt) = (on, (short)request.Outcome, Revisions.At(clock.Now));
        if (request.SaveSeed) db.SeedPackets.Add(SeedGrpcService.Kept(planting.Plant, planting, on, await gardeners.WhoAsync(context.User(), context.CancellationToken), clock.Now));
        try
        {
            await db.SaveChangesAsync(context.CancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Changed, finished or removed a moment ago. Start again from what's there.
            db.ChangeTracker.Clear();
            return await FinishPlanting(request, context);
        }

        await WithdrawAsync(planting.Id);
        return await FinishedAsync();

        async Task<FinishPlantingResponse> FinishedAsync()
        {
            var its = await AnswerAsync(planting, context.CancellationToken);
            its.SeedSays = hidden ? Switches.SeedKept : "";
            return new() { Planting = its };
        }
    }

    /// <summary>The first to finish it said how it went, but seed someone else kept from it is still theirs to record. Sent twice, it's one packet.</summary>
    private async Task KeepSeedAsync(PlantingEntity planting, DateOnly on, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var who = await gardeners.WhoAsync(context.User(), ct);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM potager.plantings WHERE id = {planting.Id} FOR UPDATE", ct);
        if (await db.SeedPackets.AnyAsync(p => p.SavedFrom == planting.Id && p.PackedOn == on, ct)) return;
        db.SeedPackets.Add(SeedGrpcService.Kept(planting.Plant, planting, on, who, clock.Now));
        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeletePlantingResponse> DeletePlanting(DeletePlantingRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Planting");
        if (await db.Plantings.Where(p => p.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Planting");
        await db.JobTicks.Where(t => t.About == id).ExecuteDeleteAsync(context.CancellationToken);
        await WithdrawAsync(id);
        return new();
    }

    /// <summary>Takes what people were told of it off their lists. It's saved by now, so whoever asked may have gone.</summary>
    private Task WithdrawAsync(Guid planting) => notifier.WithdrawAsync(PotagerModule.Id, Notifications.ReadyNotices.About(planting.ToString()), ct: CancellationToken.None);

    private async Task<PlantingEntity> FindAsync(string id, CancellationToken ct)
    {
        var key = Rpc.Id(id, "Planting");
        return await db.Plantings.Include(p => p.Plant).Include(p => p.Bed).Include(p => p.Moves).Include(p => p.Support!.Bed).Include(p => p.Packet).FirstOrDefaultAsync(p => p.Id == key, ct) ?? throw Rpc.NotFound("Planting");
    }

    private async Task SaveAsync(PlantingEntity planting, Planting said, bool add, CancellationToken ct)
    {
        var problems = new Problems();
        // Held until this is saved, so a bed can't be removed with something growing in it, and two sowing from one packet both take from it.
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var packet = planting.Packet;
        if (add && said.PacketId.Length > 0)
        {
            packet = Guid.TryParse(said.PacketId, out var packetId) ? await db.SeedPackets.FromSql($"SELECT * FROM potager.seed_packets WHERE id = {packetId} FOR UPDATE").FirstOrDefaultAsync(ct) : null;
            // Gone from the box since: what went in still did.
            problems.Check(packet is not null || said.PlantId.Length > 0, "packet_id", Gone);
        }

        var asked = said.PlantId.Length == 0 && packet is not null ? packet.PlantId.ToString() : said.PlantId;
        var plant = Guid.TryParse(asked, out var plantId) ? await db.Plants.FirstOrDefaultAsync(p => p.Id == plantId, ct) : null;
        problems.Check(plant is not null, "plant_id", asked.Length == 0 ? "Choose a plant." : Gone);
        problems.Check(!add || packet is null || plant is null || packet.PlantId == plant.Id, "packet_id", "That packet is of something else.");
        BedEntity? bed = null;
        if (said.BedId.Length > 0)
        {
            bed = Guid.TryParse(said.BedId, out var bedId) ? await db.Beds.FromSql($"SELECT * FROM potager.beds WHERE id = {bedId} FOR SHARE").FirstOrDefaultAsync(ct) : null;
            problems.Check(bed is not null, "bed_id", Gone);
        }

        // Said nothing of, it's as it was.
        var support = planting.Support;
        if (said.HasSupportId)
        {
            support = said.SupportId.Length == 0 ? null : Guid.TryParse(said.SupportId, out var supportId) ? await db.Supports.FromSql($"SELECT * FROM potager.supports WHERE id = {supportId} FOR SHARE").Include(s => s.Bed).FirstOrDefaultAsync(ct) : null;
            problems.Check(support is not null || said.SupportId.Length == 0, "support_id", Gone);
        }

        // What it climbed in the bed it was in doesn't come with it.
        if (!add && bed is not null && bed.Id != planting.BedId && support?.Id == planting.SupportId && support?.BedId == planting.BedId) support = null;
        var plot = Place(planting, said, bed, problems, add);
        problems.Check(Enum.IsDefined(said.Layout), "layout", "Choose a block or rows.");
        var (spacing, rows, count) = (problems.Number(said.SpacingCm, "spacing_cm", 500), problems.Number(said.RowSpacingCm, "row_spacing_cm", 500), (int?)problems.Number(said.Count, "count", Fit.Most));
        problems.Check(Enum.IsDefined(said.Start), "start", "Choose how it was started.");
        var given = problems.Day(said.StartedOn, "started_on");
        var started = given ?? (add ? clock.Today : planting.StartedOn);
        var ready = problems.Day(said.ReadyOn, "ready_on") ?? PlantingRules.ExpectedReady(started, SeedRules.DaysToHarvest(packet?.DaysFrom, plant?.DaysFrom));
        var finished = problems.Day(said.FinishedOn, "finished_on");
        problems.Check(said.BedId.Length > 0 || (finished is not null && !add), "bed_id", "Choose where it's growing.");
        problems.Check(Enum.IsDefined(said.Outcome), "outcome", "Say how it went.");
        foreach (var (field, says) in PlantingRules.Check(started, ready, finished, clock.Today)) problems.Add(field, says);
        planting.Note = problems.Text(said.Note, "note", 500);
        planting.Variety = problems.Text(add && said.Variety.Trim().Length == 0 && packet is not null ? packet.Variety : said.Variety, "variety", 60);
        problems.Check(Enum.IsDefined(said.CameUp), "came_up", "Say how it came up.");
        problems.Check(Enum.IsDefined(said.PacketLeft), "packet_left", "Say how much is left.");
        var movedOn = add ? null : problems.Day(said.MovedOn, "moved_on");
        problems.Check(movedOn is null || !said.AlwaysThere, "moved_on", "Say when it moved, or that it was always there: not both.");
        problems.Check(movedOn is null || (movedOn <= clock.Today && !(movedOn > finished)), "moved_on", finished is null ? "That day hasn't come yet." : "It was finished before that.");
        var used = add ? problems.Number(said.SeedsUsed, "seeds_used", 10_000) : null;
        problems.Throw();

        if (add && said.HasClimbs && plant!.Climbs is null)
        {
            // The first to say it is kept, and a page of the plant open meanwhile is out of date.
            var at = MapPlaces.After(plant.UpdatedAt, clock.Now);
            await db.Plants.Where(p => p.Id == plant.Id && p.Climbs == null).ExecuteUpdateAsync(s => s.SetProperty(p => p.Climbs, said.Climbs).SetProperty(p => p.UpdatedAt, at), ct);
            await db.Entry(plant).ReloadAsync(ct);
        }

        var moves = add ? [] : await db.PlantingMoves.Where(m => m.PlantingId == planting.Id).OrderBy(m => m.MovedAt).ThenBy(m => m.Id).ToListAsync(ct);
        if (!add) Move();
        problems.Throw();
        (planting.Plant, planting.PlantId, planting.Bed, planting.BedId) = (plant!, plant!.Id, bed, bed?.Id);
        (planting.Support, planting.SupportId) = (support, support?.Id);
        // Somebody has said it climbs.
        planting.BeforeSupports &= support is null;
        (planting.StartedOn, planting.ReadyOn, planting.FinishedOn) = (started, ready, finished);
        planting.Start = said.Start == Start.Unspecified ? plant.Start : (short)said.Start;
        planting.Outcome = finished is null ? (short)0 : (short)said.Outcome;
        planting.UpdatedAt = Revisions.At(clock.Now);
        planting.CameUp = (short)said.CameUp;
        // A pot is one place: what goes in an empty one has all of it.
        if (add && (plot ?? (bed is { WidthCm: { } across } && bed.Round() && !await db.Plantings.AnyAsync(p => p.BedId == bed.Id && p.FinishedOn == null, ct) ? new Plot(0, 0, across, across) : null)) is { } space)
        {
            (spacing, rows) = (spacing ?? packet?.SpacingCm ?? plant.SpacingFromCm, rows ?? packet?.RowSpacingCm);
            count ??= Fit.Count(space.Width, space.Length, bed!.Round(), said.Layout == Layout.Rows, spacing, rows);
        }

        (planting.Plot, planting.Layout, planting.SpacingCm, planting.RowSpacingCm, planting.Count) = (plot, (short)said.Layout, spacing, rows, count);
        if (add)
        {
            (planting.Packet, planting.PacketId, planting.SeedsUsed) = (packet, packet?.Id, used);
            if (packet is not null) Take(packet, used, said.PacketLeft);
            db.Plantings.Add(planting);
        }

        try
        {
            await db.SaveLinkedAsync("plant_id", Gone, ct);
            await sprayings.CoverAsync(planting, ct);
            await held.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (!await db.Plantings.AsNoTracking().AnyAsync(p => p.Id == planting.Id, ct)) throw Rpc.NotFound("Planting");
            Problems.Throw("revision", Revisions.Changed);
        }

        // Never less than somebody said, and nothing that's recorded is taken away: a spray too many is asked about, one too few is eaten.
        void Move()
        {
            var last = moves.LastOrDefault();
            if (bed?.Id == planting.BedId)
            {
                // The same bed, and it was there earlier than it was taken to be.
                if (last is null) return;
                var before = moves.Count > 1 && moves[^2].ArrivedOn > started ? moves[^2].ArrivedOn : started;
                if (said.AlwaysThere) last.ArrivedOn = before < last.ArrivedOn ? before : last.ArrivedOn;
                if (movedOn is not { } day || day == last.ArrivedOn) return;
                problems.Check(day < last.ArrivedOn, "moved_on", $"It's counted as there from {JobRules.Day(last.ArrivedOn, clock.Today)}. That can only be made earlier, so no warning is lost.");
                NotBefore(before, moves.Count > 1);
                if (day >= before && day < last.ArrivedOn) last.ArrivedOn = day;
                return;
            }

            // It was never in the other, so it has been here since it last moved.
            if (said.AlwaysThere) return;
            var since = last is not null && last.ArrivedOn > started ? last.ArrivedOn : started;
            NotBefore(since, last is not null);
            db.PlantingMoves.Add(new() { Id = Guid.CreateVersion7(), PlantingId = planting.Id, FromBedId = planting.BedId, ToBedId = bed?.Id, ArrivedOn = movedOn ?? since, LeftOn = movedOn ?? clock.Today, MovedAt = clock.Now });
        }

        void NotBefore(DateOnly first, bool moved) => problems.Check(!(movedOn < first), "moved_on", moved && first > started ? $"It was moved before, on {JobRules.Day(first, clock.Today)}. Give that day or a later one." : "It wasn't in the ground yet.");
    }

    /// <summary>Its place in the bed. A round one is all one place. What's there already stays, though the bed has been measured again since.</summary>
    private static Plot? Place(PlantingEntity planting, Planting said, BedEntity? bed, Problems problems, bool add)
    {
        if (said.Patch is not { } at || bed?.Round() == true) return null;
        var plot = new Plot(at.XCm, at.YCm, at.WidthCm, at.LengthCm);
        if (bed is null) return null;
        // Its place in another bed isn't one in this.
        if (!add && plot == planting.Plot) return bed.Id == planting.BedId ? plot : null;
        if (bed is not { WidthCm: { } width, LengthCm: { } length }) problems.Add("patch", "The bed hasn't been measured, so its place can't be said yet.");
        else problems.Check(plot is { X: >= 0, Y: >= 0, Width: > 0, Length: > 0 } && plot.X <= width - plot.Width && plot.Y <= length - plot.Length, "patch", "Keep it inside the bed.");
        return plot;
    }

    /// <summary>The packet after some went in: what they say is left, and what's counted less what was used. None left either way is none.</summary>
    private void Take(SeedPacketEntity packet, int? used, SeedLeft left)
    {
        if (left != SeedLeft.Unspecified) packet.AmountLeft = (short)left;
        if (packet.SeedsLeft is { } had && used is { } gone && had <= gone) packet.AmountLeft = (short)SeedLeft.None;
        packet.SeedsLeft = packet.AmountLeft == (short)SeedLeft.None ? null : packet.SeedsLeft - (used ?? 0);
        packet.UpdatedAt = Revisions.At(clock.Now);
    }

    internal static Planting ToContract(PlantingEntity p, DateOnly today, AreaNames areas, IEnumerable<string>? warnings = null, bool needsSupport = false, string noPicking = "") => new()
    {
        Id = p.Id.ToString(), PlantId = p.PlantId.ToString(), PlantName = p.Plant.Name, BedId = p.BedId?.ToString() ?? "", BedName = p.Bed?.Name ?? "", AreaName = areas.Of(p.Bed), StartedOn = p.StartedOn.Day(), Start = (Start)p.Start,
        ReadyOn = p.ReadyOn.Day(), Ready = noPicking.Length == 0 && PlantingRules.IsReady(p.ReadyOn, p.FinishedOn, today), FinishedOn = p.FinishedOn.Day(), Outcome = (Outcome)p.Outcome, Note = p.Note, Revision = Revisions.Of(p.UpdatedAt),
        PacketId = p.PacketId?.ToString() ?? "", Variety = p.Variety, CameUp = (CameUp)p.CameUp, SeedsUsed = p.SeedsUsed ?? 0,
        Patch = p.Plot is { } plot ? BedPlots.ToContract(plot) : null, Layout = (Layout)p.Layout, SpacingCm = p.SpacingCm ?? 0, RowSpacingCm = p.RowSpacingCm ?? 0, Count = p.Count ?? 0, Where = BedPlots.Where(p, areas), Warnings = { warnings ?? [] },
        SupportId = p.SupportId?.ToString() ?? "", SupportName = p.Support is { } support ? SupportText.Called(support, areas) : "", NeedsSupport = needsSupport, NoPicking = noPicking, LastMovedOn = p.Moves.MaxBy(m => (m.MovedAt, m.Id))?.ArrivedOn.Day() ?? "",
    };
}
