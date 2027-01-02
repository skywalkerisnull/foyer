using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

[Authorize(Policy = Policies.Member)]
[NeedsFeature(Switches.Seeds)]
public sealed class SeedGrpcService(PotagerDbContext db, GardenClock clock, Gardeners gardeners, GardenConditions conditions) : SeedService.SeedServiceBase
{
    private const int Most = 40;

    public override async Task<ListSeedPacketsResponse> ListSeedPackets(ListSeedPacketsRequest request, ServerCallContext context)
    {
        var packets = await db.SeedPackets.AsNoTracking().Include(p => p.Plant).Where(p => request.UsedUp || p.AmountLeft != (short)SeedLeft.None)
            .OrderBy(p => p.Plant.NameKey).ThenBy(p => p.Variety).ThenBy(p => p.Id).ToListAsync(context.CancellationToken);
        var season = await conditions.NowAsync(context.CancellationToken);
        return new() { Packets = { packets.Select(p => ToContract(p, season)) } };
    }

    public override async Task<GetSeedPacketResponse> GetSeedPacket(GetSeedPacketRequest request, ServerCallContext context)
    {
        var packet = await FindAsync(request.Id, context.CancellationToken);
        var sown = await db.Plantings.AsNoTracking().Include(p => p.Bed).Where(p => p.PacketId == packet.Id).OrderByDescending(p => p.StartedOn).ThenByDescending(p => p.Id).ToListAsync(context.CancellationToken);
        var areas = await AreaNames.ReadAsync(db, context.CancellationToken);
        return new()
        {
            Packet = ToContract(packet, await conditions.NowAsync(context.CancellationToken)),
            Sowings = { sown.Select(p => new PacketSowing { PlantingId = p.Id.ToString(), StartedOn = p.StartedOn.Day(), BedName = p.Bed?.Name ?? "", AreaName = areas.Of(p.Bed), CameUp = (CameUp)p.CameUp, Outcome = (Outcome)p.Outcome }) },
        };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<AddSeedPacketsResponse> AddSeedPackets(AddSeedPacketsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (request.Packets.Count is < 1 or > Most) Problems.Throw("packets", $"Between 1 and {Most} at a time.");
        var who = await gardeners.WhoAsync(context.User(), ct);
        var plants = await db.Plants.ToListAsync(ct);
        var problems = new Problems();
        var (packets, added) = (new List<SeedPacketEntity>(), new List<SeedPacketEntity>());
        foreach (var said in request.Packets)
        {
            problems.In = $"packets[{packets.Count}].";
            var id = Guid.CreateVersion7();
            problems.Check(said.Id.Length == 0 || (Guid.TryParse(said.Id, out id) && id != Guid.Empty && packets.All(p => p.Id != id)), "id", Problems.NotItsOwn);
            var packet = new SeedPacketEntity { Id = id, AddedBy = who };
            Fill(packet, said, Plant(said), problems);
            // Sent before: its answer was lost, or a button was pressed twice.
            if (said.Id.Length > 0 && await db.SeedPackets.AsNoTracking().Include(p => p.Plant).FirstOrDefaultAsync(p => p.Id == id, ct) is { } before)
            {
                problems.Check(packet.Plant?.NameKey == before.Plant.NameKey && packet.Variety == before.Variety && packet.PackedOn == before.PackedOn, "id", "That one's already saved. Save again to add this as well.");
                packet = before;
            }
            else added.Add(packet);

            packets.Add(packet);
        }

        problems.Throw();
        db.SeedPackets.AddRange(added);
        try
        {
            await db.SaveLinkedAsync("packets", "One of those plants has just been removed. Try again.", ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Someone else has just added a plant of the same name, or this was sent twice at once. It's there to be found now.
            db.ChangeTracker.Clear();
            if (ex.InnerException is PostgresException { ConstraintName: "PK_seed_packets" } && !await db.SeedPackets.AnyAsync(p => added.Select(a => a.Id).Contains(p.Id), ct)) Problems.Throw("packets", Problems.NotItsOwn);
            return await AddSeedPackets(request, context);
        }

        var season = await conditions.NowAsync(ct);
        return new() { Packets = { packets.Select(p => ToContract(p, season)) } };

        PlantEntity? Plant(SeedPacket said)
        {
            if (said.PlantId.Length > 0)
            {
                var known = Guid.TryParse(said.PlantId, out var id) ? plants.Find(p => p.Id == id) : null;
                problems.Check(known is not null, "plant_id", "It's been removed. Choose another.");
                return known;
            }

            var (name, key) = Problems.Tidy(problems.Text(said.PlantName, "plant_name", 60, "Say what it is."));
            if (key.Length is 0 or > 60) return null;
            if (plants.Find(p => p.NameKey == key) is { } found) return found;
            var made = new PlantEntity { Id = Guid.CreateVersion7(), Name = name, NameKey = key, Chosen = true, UpdatedAt = clock.Now };
            plants.Add(made);
            db.Plants.Add(made);
            return made;
        }
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdateSeedPacketResponse> UpdateSeedPacket(UpdateSeedPacketRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Packet ?? new(), context.CancellationToken);
        var packet = await FindAsync(said.Id, ct);
        if (said.Revision.Length > 0 && said.Revision != Revisions.Of(packet.UpdatedAt)) Problems.Throw("revision", Revisions.Changed);
        var problems = new Problems();
        var plant = Guid.TryParse(said.PlantId, out var id) ? await db.Plants.FirstOrDefaultAsync(p => p.Id == id, ct) : null;
        problems.Check(plant is not null, "plant_id", said.PlantId.Length == 0 ? "Choose a plant." : "It's been removed. Choose another.");
        Fill(packet, said, plant, problems);
        problems.Throw();
        try
        {
            await db.SaveLinkedAsync("plant_id", "It's been removed. Choose another.", ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (!await db.SeedPackets.AsNoTracking().AnyAsync(p => p.Id == packet.Id, ct)) throw Rpc.NotFound("Seed packet");
            Problems.Throw("revision", Revisions.Changed);
        }

        return new() { Packet = ToContract(packet, await conditions.NowAsync(ct)) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeleteSeedPacketResponse> DeleteSeedPacket(DeleteSeedPacketRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Seed packet");
        if (await db.SeedPackets.Where(p => p.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Seed packet");
        return new();
    }

    public override async Task<ListSeedsToBuyResponse> ListSeedsToBuy(ListSeedsToBuyRequest request, ServerCallContext context)
    {
        var (today, ct) = (clock.Today, context.CancellationToken);
        var season = await conditions.NowAsync(ct);
        var wanted = await db.Plants.AsNoTracking().Where(p => p.Chosen && p.Start != (short)Start.Seedling && p.Start != (short)Start.Cutting).OrderBy(p => p.NameKey).ToListAsync(ct);
        var box = (await db.SeedPackets.AsNoTracking().Include(p => p.Plant).Where(p => p.AmountLeft != (short)SeedLeft.None).ToListAsync(ct)).ToLookup(p => p.PlantId, p => AgeOf(p, season));
        return new()
        {
            Seeds =
            {
                from p in wanted
                let why = SeedRules.ToBuy(season.ByMonths(p)?.Advice ?? default, [.. box[p.Id]])
                where why is not null
                select new SeedToBuy { PlantId = p.Id.ToString(), PlantName = p.Name, Why = why },
            },
        };
    }

    private async Task<SeedPacketEntity> FindAsync(string id, CancellationToken ct)
    {
        var key = Rpc.Id(id, "Seed packet");
        return await db.SeedPackets.Include(p => p.Plant).FirstOrDefaultAsync(p => p.Id == key, ct) ?? throw Rpc.NotFound("Seed packet");
    }

    private void Fill(SeedPacketEntity packet, SeedPacket said, PlantEntity? plant, Problems problems)
    {
        if (plant is not null) (packet.Plant, packet.PlantId) = (plant, plant.Id);
        packet.Variety = problems.Text(said.Variety, "variety", 60);
        problems.Check(Enum.IsDefined(said.Origin), "origin", "Choose bought, saved or given.");
        packet.Origin = said.Origin == SeedOrigin.Unspecified ? (short)SeedOrigin.Bought : (short)said.Origin;
        packet.Supplier = problems.Text(said.Supplier, "supplier", 60);
        packet.PackedOn = problems.Day(said.PackedOn, "packed_on");
        problems.Check(!(packet.PackedOn > clock.Today), "packed_on", "That day hasn't come yet.");
        packet.UseBy = problems.Day(said.UseBy, "use_by");
        problems.Check(Enum.IsDefined(said.Left), "left", "Say how much is left.");
        packet.AmountLeft = said.Left == SeedLeft.Unspecified ? (short)SeedLeft.Plenty : (short)said.Left;
        var counted = problems.Number(said.SeedsLeft, "seeds_left", 10_000);
        packet.SeedsLeft = said.Left == SeedLeft.None ? null : counted;
        packet.KeptIn = problems.Text(said.KeptIn, "kept_in", 60);
        packet.DepthMm = problems.Number(said.DepthMm, "depth_mm", 500);
        packet.SpacingCm = problems.Number(said.SpacingCm, "spacing_cm", 2000);
        packet.RowSpacingCm = problems.Number(said.RowSpacingCm, "row_spacing_cm", 2000);
        packet.DaysFrom = problems.Number(said.DaysFrom, "days_from", 3650);
        packet.DaysTo = problems.Number(said.DaysTo, "days_to", 3650);
        problems.Check(packet.DaysTo is null || packet.DaysTo >= (packet.DaysFrom ?? short.MaxValue), "days_to", "The second number can't be less than the first.");
        packet.Note = problems.Text(said.Note, "note", 500);
        packet.UpdatedAt = Revisions.At(clock.Now);
    }

    /// <summary>Seed kept from the family's own plants, to be finished on its own page.</summary>
    internal static SeedPacketEntity Kept(PlantEntity plant, PlantingEntity? from, DateOnly on, Guid? who, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(), Plant = plant, PlantId = plant.Id, Variety = from?.Variety ?? "", Origin = (short)SeedOrigin.Saved, PackedOn = on, AmountLeft = (short)SeedLeft.Plenty,
        Source = from, SavedFrom = from?.Id, AddedBy = who, UpdatedAt = Revisions.At(now),
    };

    internal static Freshness AgeOf(SeedPacketEntity p, Conditions season) => SeedRules.Age(SeedRules.GoodUntil(p.UseBy, p.PackedOn, p.Plant.SeedKeepsYears), season.Today, season.UseWithin);

    internal static SeedPacket ToContract(SeedPacketEntity p, Conditions season)
    {
        var (advised, today) = (season.For(p.Plant, p.DaysFrom), season.Today);
        return new()
        {
            Id = p.Id.ToString(), PlantId = p.PlantId.ToString(), PlantName = p.Plant.Name, Variety = p.Variety, Origin = (SeedOrigin)p.Origin, Supplier = p.Supplier, PackedOn = p.PackedOn.Day(), UseBy = p.UseBy.Day(),
            Left = (SeedLeft)p.AmountLeft, SeedsLeft = p.SeedsLeft ?? 0, KeptIn = p.KeptIn, DepthMm = p.DepthMm ?? 0, SpacingCm = p.SpacingCm ?? 0, RowSpacingCm = p.RowSpacingCm ?? 0, DaysFrom = p.DaysFrom ?? 0, DaysTo = p.DaysTo ?? 0,
            Note = p.Note, SavedFrom = p.SavedFrom?.ToString() ?? "", GoodUntil = SeedRules.GoodUntil(p.UseBy, p.PackedOn, p.Plant.SeedKeepsYears).Day(), Age = (SeedAge)AgeOf(p, season), Advice = advised?.Advice ?? default, Why = advised?.Why ?? "",
            Revision = Revisions.Of(p.UpdatedAt),
        };
    }
}
