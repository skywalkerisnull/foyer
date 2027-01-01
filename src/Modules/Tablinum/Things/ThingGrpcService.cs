using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Tablinum.Contracts.Things.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Things;

[Authorize(Policy = Policies.Member)]
public sealed class ThingGrpcService(TablinumDbContext db, HomeClock clock, INotifier notifier) : ThingService.ThingServiceBase
{
    public override async Task<ListThingsResponse> ListThings(ListThingsRequest request, ServerCallContext context) =>
        new() { Things = { (await db.Things.AsNoTracking().ToListAsync(context.CancellationToken)).OrderBy(t => t.Place.Length == 0).ThenBy(t => t.Place, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id).Select(ToContract) } };

    public override async Task<GetThingResponse> GetThing(GetThingRequest request, ServerCallContext context)
    {
        var thing = await FindAsync(request.Id, context.CancellationToken);
        var answer = ToContract(thing);
        var receipts = context.GetHttpContext().User.May(TablinumPermissions.Costs);
        var papers = await db.Papers.AsNoTracking().Include(p => p.Work).Where(p => p.ThingId == thing.Id && (receipts || p.Kind != (short)PaperKind.Receipt)).OrderByDescending(p => p.AddedAt).ToListAsync(context.CancellationToken);
        answer.Papers.AddRange(papers.Select(p => PaperGrpcService.ToContract(p, clock, thing.Name)));
        return new GetThingResponse { Thing = answer };
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<CreateThingResponse> CreateThing(CreateThingRequest request, ServerCallContext context)
    {
        var thing = new ThingEntity { Id = Guid.CreateVersion7(), CreatedAt = clock.Now };
        Apply(thing, request.Thing);
        db.Things.Add(thing);
        await db.SaveChangesAsync(context.CancellationToken);
        return new CreateThingResponse { Thing = ToContract(thing) };
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<UpdateThingResponse> UpdateThing(UpdateThingRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Thing?.Id, "Thing");
        await using var transaction = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var thing = await db.Things.Where(t => t.Id == id).ForNoKeyUpdate().FirstOrDefaultAsync(context.CancellationToken) ?? throw Checks.NotFound("Thing");
        Checks.Unchanged(request.Thing!.Revision, thing.Revision);
        Apply(thing, request.Thing);
        thing.Revision++;
        await db.SaveChangesAsync(context.CancellationToken);
        await transaction.CommitAsync(context.CancellationToken);
        return new UpdateThingResponse { Thing = ToContract(thing) };
    }

    [Authorize(Policy = TablinumPermissions.Things)]
    public override async Task<DeleteThingResponse> DeleteThing(DeleteThingRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Id, "Thing");
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.Things.Where(t => t.Id == id).ForUpdate().Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct) is null) throw Checks.NotFound("Thing");
        // A round of several things goes on without this one, with its history.
        foreach (var round in await db.Jobs.Where(j => j.ThingId == id && j.RoomId == null && j.Also.Any()).OrderBy(j => j.Id).ForUpdate().ToListAsync(ct))
        {
            var next = await db.JobThings.Where(a => a.JobId == round.Id).OrderBy(a => a.Thing.Name).ThenBy(a => a.ThingId).FirstAsync(ct);
            round.ThingId = next.ThingId;
            round.Revision++;
            db.JobThings.Remove(next);
            await db.Work.Where(w => w.JobId == round.Id).ExecuteUpdateAsync(w => w.SetProperty(x => x.ThingId, next.ThingId), ct);
        }

        await db.SaveChangesAsync(ct);
        var jobs = await db.Jobs.Where(j => j.ThingId == id).Select(j => j.Id).ToListAsync(ct);
        await db.Things.Where(t => t.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        foreach (var job in jobs) await notifier.WithdrawAsync(TablinumModule.Id, Upkeep.Reminders.About(job.ToString()), ct: CancellationToken.None);
        return new DeleteThingResponse();
    }

    private async Task<ThingEntity> FindAsync(string? said, CancellationToken ct)
    {
        var id = Checks.Known(said, "Thing");
        return await db.Things.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw Checks.NotFound("Thing");
    }

    private void Apply(ThingEntity thing, Thing? said)
    {
        said ??= new Thing();
        var check = new Checks();
        thing.Name = check.Text("name", said.Name, 80, "Enter a name.");
        thing.Place = check.Text("place", said.Place, 60);
        if (!Enum.IsDefined(said.Kind)) check.Wrong("kind", "Choose one of the kinds.");
        thing.Kind = (short)(said.Kind == ThingKind.Unspecified ? ThingKind.Other : said.Kind);
        thing.Make = check.Text("make", said.Make, 80);
        thing.Model = check.Text("model", said.Model, 80);
        thing.Serial = check.Text("serial", said.Serial, 80);
        thing.BoughtOn = check.Date("boughtOn", said.BoughtOn);
        thing.BoughtFrom = check.Text("boughtFrom", said.BoughtFrom, 80);
        thing.WarrantyUntil = check.Date("warrantyUntil", said.WarrantyUntil);
        if (thing.WarrantyUntil < thing.BoughtOn) check.Wrong("warrantyUntil", "This is before it was bought.");
        thing.Notes = check.Text("notes", said.Notes, 2000, lines: true);
        check.Done();
        thing.UpdatedAt = clock.Now;
    }

    private static Thing ToContract(ThingEntity t) => new()
    {
        Id = t.Id.ToString(), Name = t.Name, Place = t.Place, Kind = (ThingKind)t.Kind, Make = t.Make, Model = t.Model, Serial = t.Serial,
        BoughtOn = t.BoughtOn.Iso(), BoughtFrom = t.BoughtFrom, WarrantyUntil = t.WarrantyUntil.Iso(), Notes = t.Notes, Revision = t.Revision.ToString(CultureInfo.InvariantCulture),
    };
}
