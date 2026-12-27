using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Upkeep;

[Authorize(Policy = Policies.Member)]
public sealed class ConsumableGrpcService(TablinumDbContext db) : ConsumableService.ConsumableServiceBase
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
        var one = await db.Consumables.FirstOrDefaultAsync(c => c.Id == id, context.CancellationToken) ?? throw Checks.NotFound("Consumable");
        Apply(one, request.Consumable);
        await SaveAsync(context.CancellationToken);
        return new UpdateConsumableResponse { Consumable = await OneAsync(id, context.CancellationToken) };
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<CountConsumableResponse> CountConsumable(CountConsumableRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Id, "Consumable");
        var check = new Checks();
        var ct = context.CancellationToken;
        // Each in one statement, so two people counting at once don't lose either.
        var counted = 0;
        switch (request.ChangeCase)
        {
            case CountConsumableRequest.ChangeOneofCase.Left:
                var left = check.Number("left", request.Left, 0, Most);
                check.Done();
                counted = await db.Consumables.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Remaining, left), ct);
                break;
            case CountConsumableRequest.ChangeOneofCase.Bought:
                var bought = check.Number("bought", request.Bought, 1, Most);
                check.Done();
                counted = await db.Consumables.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Remaining, c => c.Remaining + bought > Most ? Most : c.Remaining + bought), ct);
                break;
            default:
                throw Checks.Invalid("left", "Say how many are left, or how many were bought.");
        }

        return counted == 0 ? throw Checks.NotFound("Consumable") : new CountConsumableResponse { Consumable = await OneAsync(id, ct) };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<DeleteConsumableResponse> DeleteConsumable(DeleteConsumableRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Id, "Consumable");
        if (await db.Consumables.Where(c => c.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Checks.NotFound("Consumable");
        return new DeleteConsumableResponse();
    }

    private IQueryable<ConsumableEntity> All => db.Consumables.AsNoTracking().Include(c => c.Uses).ThenInclude(u => u.Job);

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

    private static Consumable ToContract(ConsumableEntity c)
    {
        var needs = c.Uses.Select(u => new Need(u.Job.Name, u.Job.NextDue, u.Amount)).OrderBy(n => n.Due).ToList();
        var shortage = Shortages.Of(c.Remaining, needs);
        return new Consumable
        {
            Id = c.Id.ToString(), Name = c.Name, Size = c.Size, Left = c.Remaining, Note = c.Note, UsedFor = { needs.Select(n => n.Job) },
            ShortBy = shortage?.ShortBy ?? 0, NeededBy = (shortage?.By).Iso(), NeededFor = shortage?.For ?? "",
        };
    }
}
