using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Mise.Contracts.Plans.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;

namespace Mise.Server.Plans;

/// <summary>Shopping for some days from today, and starting a list again (ADR-0018).</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed class ShoppingGrpcService(MealPlanGrpcService plans, MiseDbContext db, TimeProvider clock, IZones zones, ISettings settings, WeekRule rule) : ShoppingService.ShoppingServiceBase
{
    public override async Task<GetShoppingDaysResponse> GetShoppingDays(GetShoppingDaysRequest request, ServerCallContext context) =>
        new() { ShoppingList = await plans.ShoppingListAsync(await DaysAsync(request.Days, context.CancellationToken), context) };

    public override async Task<CheckShoppingDaysResponse> CheckShoppingDays(CheckShoppingDaysRequest request, ServerCallContext context)
    {
        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        await plans.CheckAsync(await DaysAsync(request.Days, context.CancellationToken, writes: true), request.Keys, request.Checked, request.Seen, request.MadeTime, context);
        await tx.CommitAsync(context.CancellationToken);
        return new();
    }

    [Authorize(Policy = MisePolicies.Shopping)]
    public override async Task<FinishShoppingDaysResponse> FinishShoppingDays(FinishShoppingDaysRequest request, ServerCallContext context)
    {
        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var start = await plans.FinishAsync(await DaysAsync(request.Days, context.CancellationToken, writes: true), null, null, request.OnlyTicked, context);
        await tx.CommitAsync(context.CancellationToken);
        return new() { Start = MealPlanGrpcService.ToContract(start) };
    }

    [Authorize(Policy = MisePolicies.Shopping)]
    public override async Task<SendShoppingDaysToColesResponse> SendShoppingDaysToColes(SendShoppingDaysToColesRequest request, ServerCallContext context)
    {
        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var (url, lines) = await plans.SendAsync(await DaysAsync(request.Days, context.CancellationToken, writes: true), request.Again, context);
        await tx.CommitAsync(context.CancellationToken);
        return new() { Url = url, Lines = { lines } };
    }

    [Authorize(Policy = MisePolicies.Shopping)]
    public override async Task<StartShoppingAgainResponse> StartShoppingAgain(StartShoppingAgainRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (request.Kind is not (ShoppingStartKind.Unticked or ShoppingStartKind.Fresh)) throw RpcErrors.Invalid("kind", "Say whether to untick everything or begin a fresh shop.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var scope = request.ListCase == StartShoppingAgainRequest.ListOneofCase.WeekStart
            ? ShoppingScope.Week(Weeks.TryParse(request.WeekStart, out var day) ? Weeks.StartOf(day, await rule.HoldAsync(db, ct)) : throw RpcErrors.Invalid("week_start", "Give the week as a date, YYYY-MM-DD."))
            : await DaysAsync(request.Days, ct, writes: true);
        var start = await plans.StartAgainAsync(scope, request.Kind, context);
        await tx.CommitAsync(ct);
        return new() { Start = MealPlanGrpcService.ToContract(start) };
    }

    [Authorize(Policy = MisePolicies.Shopping)]
    public override async Task<UndoStartShoppingAgainResponse> UndoStartShoppingAgain(UndoStartShoppingAgainRequest request, ServerCallContext context)
    {
        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        await plans.UndoStartAsync(request.Number, context);
        await tx.CommitAsync(context.CancellationToken);
        return new();
    }

    private async Task<ShoppingScope> DaysAsync(ShoppingDays? days, CancellationToken ct, bool writes = false)
    {
        var starts = writes ? await rule.HoldAsync(db, ct) : (await rule.ReadAsync(db, ct)).Starts;
        var from = Weeks.Today(clock, zones);
        if (days is { FromDate.Length: > 0 } && !Weeks.TryParse(days.FromDate, out from)) throw RpcErrors.Invalid("days.from_date", "Give the day as YYYY-MM-DD.");
        var until = ShoppingScope.Ahead(from, settings.Get(MiseSettings.ShopAhead), starts);
        if (days is { UntilDate.Length: > 0 } && !Weeks.TryParse(days.UntilDate, out until)) throw RpcErrors.Invalid("days.until_date", "Give the day as YYYY-MM-DD.");
        if (until < from) throw RpcErrors.Invalid("days.until_date", "The last day is before the first.");
        if (until > from.AddDays(ShoppingScope.MostDays - 1)) throw RpcErrors.Invalid("days.until_date", $"A list is for {ShoppingScope.MostDays} days at most.");
        return ShoppingScope.Days(from, until);
    }
}
