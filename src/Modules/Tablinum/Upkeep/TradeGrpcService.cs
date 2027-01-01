using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Upkeep;

[Authorize(Policy = Policies.Member)]
public sealed class TradeGrpcService(TablinumDbContext db) : TradeService.TradeServiceBase
{
    public override async Task<ListTradesResponse> ListTrades(ListTradesRequest request, ServerCallContext context) =>
        new() { Trades = { (await ReadAsync(db.Trades, context)).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase) } };

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<CreateTradeResponse> CreateTrade(CreateTradeRequest request, ServerCallContext context)
    {
        var trade = new TradeEntity { Id = Guid.CreateVersion7() };
        Apply(trade, request.Trade);
        db.Trades.Add(trade);
        await db.SaveChangesAsync(context.CancellationToken);
        return new CreateTradeResponse { Trade = await OneAsync(trade.Id, context) };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<UpdateTradeResponse> UpdateTrade(UpdateTradeRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Trade?.Id, "Trade");
        await using var transaction = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var trade = await db.Trades.Where(t => t.Id == id).ForUpdate().FirstOrDefaultAsync(context.CancellationToken) ?? throw Checks.NotFound("Trade");
        Checks.Unchanged(request.Trade!.Revision, trade.Revision);
        Apply(trade, request.Trade);
        trade.Revision++;
        await db.SaveChangesAsync(context.CancellationToken);
        await transaction.CommitAsync(context.CancellationToken);
        return new UpdateTradeResponse { Trade = await OneAsync(id, context) };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<DeleteTradeResponse> DeleteTrade(DeleteTradeRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Id, "Trade");
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Deleting a thing takes away what was done to it, and this writes to it. One waits for the other from the start.
        await db.HoldThingsAsync(ct);
        // And so are the jobs they're booked for, as whoever books one or finishes it holds the job first.
        await db.Jobs.Where(j => j.Bookings.Any(b => b.TradeId == id)).OrderBy(j => j.Id).ForUpdate().Select(j => j.Id).ToListAsync(ct);
        if (await db.Trades.Where(t => t.Id == id).ExecuteDeleteAsync(ct) == 0) throw Checks.NotFound("Trade");
        await transaction.CommitAsync(ct);
        return new DeleteTradeResponse();
    }

    private async Task<Trade> OneAsync(Guid id, ServerCallContext context) => (await ReadAsync(db.Trades.Where(t => t.Id == id), context)) is [var one] ? one : throw Checks.NotFound("Trade");

    private static async Task<IReadOnlyList<Trade>> ReadAsync(IQueryable<TradeEntity> which, ServerCallContext context)
    {
        var costs = context.GetHttpContext().User.May(TablinumPermissions.Costs);
        var trades = await which.AsNoTracking().Select(t => new
        {
            Trade = t,
            Last = t.Work.OrderByDescending(w => w.DoneOn).ThenByDescending(w => w.RecordedAt).Select(w => new { w.What, Thing = w.Thing != null ? w.Thing.Name : w.Place, w.DoneOn, w.CostCents }).FirstOrDefault(),
        }).ToListAsync(context.CancellationToken);
        return
        [
            .. trades.Select(t => new Trade
            {
                Id = t.Trade.Id.ToString(), Name = t.Trade.Name, Does = t.Trade.Does, Phone = t.Trade.Phone, Note = t.Trade.Note, Revision = t.Trade.Revision.ToString(CultureInfo.InvariantCulture),
                LastWork = t.Last?.What ?? "", LastThing = t.Last?.Thing ?? "", LastOn = (t.Last?.DoneOn).Iso(), LastCostCents = costs ? t.Last?.CostCents ?? 0 : 0,
            }),
        ];
    }

    internal static string Phone(Checks check, string field, string said)
    {
        var phone = check.Text(field, said, 30);
        // It's put in a link that rings it.
        if (!phone.All(c => char.IsAsciiDigit(c) || c is ' ' or '+' or '(' or ')' or '-')) check.Wrong(field, "Use digits, spaces and + ( ) - only.");
        return phone;
    }

    private static void Apply(TradeEntity trade, Trade? said)
    {
        said ??= new Trade();
        var check = new Checks();
        trade.Name = check.Text("name", said.Name, 80, "Enter a name.");
        trade.Does = check.Text("does", said.Does, 60);
        trade.Phone = Phone(check, "phone", said.Phone);
        trade.Note = check.Text("note", said.Note, 1000, lines: true);
        check.Done();
    }
}
