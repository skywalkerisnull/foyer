using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>Lawns and hedges.</summary>
[Authorize(Policy = Policies.Member)]
public sealed class GroundGrpcService(PotagerDbContext db, GardenClock clock, Sprayings sprayings) : GroundService.GroundServiceBase
{
    private const int MostMetres = 100_000, MostCm = 100_000;

    public override async Task<ListGroundsResponse> ListGrounds(ListGroundsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var all = await db.Grounds.AsNoTracking().OrderBy(g => g.NameKey).ToListAsync(ct);
        if (all.Count == 0) return new();
        var (areas, off) = (await AreaNames.ReadAsync(db, ct), await sprayings.KeepOffAsync(ct));
        return new() { Grounds = { all.Select(g => ToContract(g, areas, off)) } };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreateGroundResponse> CreateGround(CreateGroundRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Ground ?? new(), context.CancellationToken);
        var id = Guid.CreateVersion7();
        if (said.Id.Length > 0)
        {
            if (!Guid.TryParse(said.Id, out id) || id == Guid.Empty) Problems.Throw("id", "That isn't an id.");
            if (await db.Grounds.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct) is { } before)
            {
                // Sent twice, it's there once.
                if (before.Name != Problems.Tidy(said.Name).Name || before.Kind != (short)said.Kind) Problems.Throw("id", "That one's already saved. Save again to add this as well.");
                return new() { Ground = await AnswerAsync(before, ct) };
            }
        }

        var ground = new GroundEntity { Id = id, Kind = (short)said.Kind };
        db.Grounds.Add(ground);
        await SaveAsync(ground, said, ct);
        return new() { Ground = await AnswerAsync(ground, ct) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdateGroundResponse> UpdateGround(UpdateGroundRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Ground ?? new(), context.CancellationToken);
        var id = Rpc.Id(said.Id, "Ground");
        var ground = await db.Grounds.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw Rpc.NotFound("Ground");
        if (said.Revision.Length > 0 && said.Revision != Revisions.Of(ground.UpdatedAt)) Problems.Throw("revision", Revisions.Changed);
        await SaveAsync(ground, said, ct);
        return new() { Ground = await AnswerAsync(ground, ct) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeleteGroundResponse> DeleteGround(DeleteGroundRequest request, ServerCallContext context)
    {
        var (id, ct) = (Rpc.Id(request.Id, "Ground"), context.CancellationToken);
        // Its chores go with it, and with them what would say to keep off. Somebody may still be told not to walk there.
        if ((await sprayings.KeepOffAsync(ct)).TryGetValue(id, out var off)) Problems.Throw("id", $"It was sprayed. {off.Says} Remove it after that.");
        if (await db.Grounds.Where(g => g.Id == id).ExecuteDeleteAsync(ct) == 0) throw Rpc.NotFound("Ground");
        return new();
    }

    private async Task SaveAsync(GroundEntity ground, Ground said, CancellationToken ct)
    {
        var problems = new Problems();
        var lawn = ground.Kind == (short)GroundKind.Lawn;
        problems.Check(ground.Kind is (short)GroundKind.Lawn or (short)GroundKind.Hedge, "kind", "Choose a lawn or a hedge.");
        (ground.Name, ground.NameKey) = problems.Name(said.Name, "Give it a name.");
        ground.Note = problems.Text(said.Note, "note", 500);
        problems.Check(said.SquareMetres is >= 0 and <= MostMetres && (lawn || said.SquareMetres == 0), "square_metres", "Between 1 and 100,000, or leave it empty.");
        problems.Check(said.LengthCm == 0 || (!lawn && said.LengthCm is >= 10 and <= MostCm), "length_cm", "Between 10 cm and 1 km, or leave it empty.");
        (ground.SquareMetres, ground.LengthCm) = (said.SquareMetres == 0 ? null : said.SquareMetres, said.LengthCm == 0 ? null : said.LengthCm);
        // Held until this is saved: an area isn't made smaller, or removed, under it.
        await using var held = await db.Database.BeginTransactionAsync(ct);
        (ground.AreaId, ground.X1Cm, ground.Y1Cm, ground.X2Cm, ground.Y2Cm, ground.Round) = (null, null, null, null, null, false);
        if (said.Place is { } at)
        {
            var areas = await MapPlaces.AreasAsync(db, ct);
            if ((at.AreaId.Length > 0 ? areas.FirstOrDefault(a => a.Id.ToString() == at.AreaId) : areas.Count == 1 ? areas[0] : null) is not { } area)
                problems.Add("place.area_id", areas.Count == 0 ? "Say how big the garden is first, or leave it off the map." : at.AreaId.Length > 0 ? "That area isn't there any more." : "Say which area.");
            else
            {
                problems.Check(MapGeometry.Inside(at.X1Cm, at.Y1Cm, area.WidthCm, area.LengthCm), "place.x1_cm", $"Its {(lawn ? "first corner" : "first end")} has to be on the map.");
                problems.Check(MapGeometry.Inside(at.X2Cm, at.Y2Cm, area.WidthCm, area.LengthCm), "place.x2_cm", $"Its other {(lawn ? "corner" : "end")} has to be on the map.");
                var (wide, down) = (Math.Abs(at.X2Cm - at.X1Cm), Math.Abs(at.Y2Cm - at.Y1Cm));
                problems.Check(lawn ? Math.Min(wide, down) >= MapGeometry.LeastBed : Math.Max(wide, down) >= MapGeometry.LeastBed, "place.x2_cm", lawn ? "Make it at least 10 cm each way." : "Make it at least 10 cm long.");
                problems.Check(lawn || !at.Round, "place.round", "Only a lawn can be round.");
                (ground.AreaId, ground.X1Cm, ground.Y1Cm, ground.X2Cm, ground.Y2Cm, ground.Round) = (area.Id, at.X1Cm, at.Y1Cm, at.X2Cm, at.Y2Cm, at.Round);
            }
        }

        problems.Throw();
        ground.UpdatedAt = MapPlaces.After(ground.UpdatedAt, clock.Now);
        await db.SaveNamedAsync("Ground", ground.Name, ct);
        await held.CommitAsync(ct);
    }

    private async Task<Ground> AnswerAsync(GroundEntity ground, CancellationToken ct) => ToContract(ground, await AreaNames.ReadAsync(db, ct), await sprayings.KeepOffAsync(ct));

    private static Ground ToContract(GroundEntity g, AreaNames areas, IReadOnlyDictionary<Guid, KeptOff> off) => new()
    {
        Id = g.Id.ToString(), Kind = (GroundKind)g.Kind, Name = g.Name, SquareMetres = g.SquareMetres ?? 0, LengthCm = g.LengthCm ?? 0, Note = g.Note, Revision = Revisions.Of(g.UpdatedAt), Size = Size(g), AreaName = areas.Of(g.AreaId), KeepOff = off.GetValueOrDefault(g.Id)?.Says ?? "",
        Place = g.AreaId is null ? null : new() { AreaId = g.AreaId.ToString(), X1Cm = g.X1Cm!.Value, Y1Cm = g.Y1Cm!.Value, X2Cm = g.X2Cm!.Value, Y2Cm = g.Y2Cm!.Value, Round = g.Round },
    };

    /// <summary>As it was measured, or else by the map.</summary>
    internal static string Size(GroundEntity g)
    {
        static string One(double n) => n.ToString(n < 10 ? "0.#" : "#,0", CultureInfo.InvariantCulture);
        if (g.Kind == (short)GroundKind.Lawn)
            return g.SquareMetres is { } typed ? One(typed) + " m²" : g.Line is { } box ? $"About {One(Math.Abs((box.X2 - box.X1) * (box.Y2 - box.Y1)) / 10_000 * (g.Round ? Math.PI / 4 : 1))} m²" : "";
        return g.LengthCm is { } cm ? One(cm / 100.0) + " m long" : g.Line is { } line ? $"About {One(line.Length / 100)} m long" : "";
    }
}
