using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Upkeep;

[Authorize(Policy = Policies.Member)]
public sealed class ConsumableGrpcService(TablinumDbContext db, HomeClock clock, ISettings settings) : ConsumableService.ConsumableServiceBase
{
    public const int Most = 9999;

    public override async Task<ListConsumablesResponse> ListConsumables(ListConsumablesRequest request, ServerCallContext context) =>
        new() { Consumables = { (await All.ToListAsync(context.CancellationToken)).OrderBy(c => c.NameKey, StringComparer.Ordinal).Select(ToContract) } };

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<CreateConsumableResponse> CreateConsumable(CreateConsumableRequest request, ServerCallContext context)
    {
        var one = new ConsumableEntity { Id = Guid.CreateVersion7() };
        Apply(one, request.Consumable);
        db.Consumables.Add(one);
        await SaveAsync(context.CancellationToken);
        return new CreateConsumableResponse { Consumable = await OneAsync(one.Id, context.CancellationToken) };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<UpdateConsumableResponse> UpdateConsumable(UpdateConsumableRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Consumable?.Id, "Consumable");
        await using var transaction = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var one = await LockAsync(id, context.CancellationToken);
        Checks.Unchanged(request.Consumable!.Revision, one.Revision);
        Apply(one, request.Consumable);
        one.Revision++;
        await SaveAsync(context.CancellationToken);
        await transaction.CommitAsync(context.CancellationToken);
        return new UpdateConsumableResponse { Consumable = await OneAsync(id, context.CancellationToken) };
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<CountConsumableResponse> CountConsumable(CountConsumableRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Id, "Consumable");
        var ct = context.CancellationToken;
        var check = new Checks();
        var buying = request.ChangeCase == CountConsumableRequest.ChangeOneofCase.Bought;
        if (!buying && request.ChangeCase != CountConsumableRequest.ChangeOneofCase.Left) throw Checks.Invalid("left", "Say how many are left, or how many were bought.");
        var count = buying ? check.Number("bought", request.Bought, 1, Most) : check.Number("left", request.Left, 0, Most);
        check.Done();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Held, so two people counting at once don't lose either.
        var one = await LockAsync(id, ct);
        if (buying)
        {
            var purchase = Checks.Own("purchaseId", request.PurchaseId);
            await db.InTurnAsync(purchase, ct);
            if (await db.Purchases.AsNoTracking().FirstOrDefaultAsync(p => p.Id == purchase, ct) is { } there)
            {
                return (there.ConsumableId, there.Amount) == (id, count) ? new CountConsumableResponse { Consumable = await OneAsync(id, ct) } : throw Checks.Invalid("purchaseId", Checks.Saved);
            }

            db.Purchases.Add(new PurchaseEntity { Id = purchase, ConsumableId = id, Amount = count, At = clock.Now });
        }

        one.Remaining = buying ? Math.Min(Most, one.Remaining + count) : count;
        one.Revision++;
        await db.SaveNewAsync("purchaseId", ct);
        await transaction.CommitAsync(ct);
        return new CountConsumableResponse { Consumable = await OneAsync(id, ct) };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<DeleteConsumableResponse> DeleteConsumable(DeleteConsumableRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Id, "Consumable");
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Deleting a thing takes away what its jobs use, and so does this. One waits for the other from the start.
        await db.HoldThingsAsync(ct);
        if (await db.Consumables.Where(c => c.Id == id).ExecuteDeleteAsync(ct) == 0) throw Checks.NotFound("Consumable");
        await transaction.CommitAsync(ct);
        return new DeleteConsumableResponse();
    }

    private IQueryable<ConsumableEntity> All => WithNeeds(db);

    /// <summary>With the jobs that use them, when those are on, and the rooms whose battery they are.</summary>
    internal static IQueryable<ConsumableEntity> WithNeeds(TablinumDbContext db) => db.Consumables.AsNoTracking().Include(c => c.Uses).ThenInclude(u => u.Job).ThenInclude(j => j.Bookings.Where(b => b.WorkId == null)).Include(c => c.Rooms);

    internal static Shortage? ShortageOf(ConsumableEntity c, bool spare) => Shortages.Of(c.Remaining, Needs(c), spare ? c.Rooms.Select(r => r.BatteryCount).DefaultIfEmpty().Max() : 0);
    private static IEnumerable<Need> Needs(ConsumableEntity c) => c.Uses.Where(u => u.Job.Day is not null).Select(u => new Need(u.Job.Name, u.Job.Day!.Value, u.Amount));

    private async Task<ConsumableEntity> LockAsync(Guid id, CancellationToken ct) =>
        await db.Consumables.Where(c => c.Id == id).ForUpdate().FirstOrDefaultAsync(ct) ?? throw Checks.NotFound("Consumable");

    private async Task<Consumable> OneAsync(Guid id, CancellationToken ct) => ToContract(await All.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw Checks.NotFound("Consumable"));

    private static void Apply(ConsumableEntity one, Consumable? said)
    {
        said ??= new Consumable();
        var check = new Checks();
        one.Name = check.Text("name", said.Name, 80, "Enter a name.");
        one.Size = check.Text("size", said.Size, 80);
        one.Remaining = check.Number("left", said.Left, 0, Most);
        one.Note = check.Text("note", said.Note, 300);
        check.Done();
        one.NameKey = $"{one.Name}\n{one.Size}".ToLowerInvariant();
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw Checks.Invalid("name", "There's already one with that name and size.");
        }
    }

    private Consumable ToContract(ConsumableEntity c)
    {
        var needs = Needs(c).OrderBy(n => n.Due).ToList();
        var shortage = ShortageOf(c, settings.Get(TablinumSettings.SpareBattery));
        return new Consumable
        {
            Id = c.Id.ToString(), Name = c.Name, Size = c.Size, Left = c.Remaining, Note = c.Note, Revision = c.Revision.ToString(CultureInfo.InvariantCulture), UsedFor = { needs.Select(n => n.Job).Concat(c.Uses.Where(u => u.Job.WhenNeeded && u.Job.Day is null).Select(u => u.Job.Name)) },
            ShortBy = shortage?.ShortBy ?? 0, NeededBy = (shortage?.By).Iso(), NeededFor = shortage?.For ?? "",
        };
    }
}
