using System.Data;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Budgets;

/// <summary>The day weeks start on (<see cref="WeekRule"/>), what another would do, and changing it.</summary>
public sealed partial class BudgetGrpcService
{
    /// <summary>How long a change waits for whoever is saving something in a budget, as PostgreSQL has it.</summary>
    private const string WaitForWriters = "5s";

    public override async Task<GetWeekStartResponse> GetWeekStart(GetWeekStartRequest request, ServerCallContext context) =>
        new() { WeekStart = await WeekStartMessageAsync(context.CancellationToken) };

    public override async Task<PreviewWeekStartResponse> PreviewWeekStart(PreviewWeekStartRequest request, ServerCallContext context)
    {
        var (ct, then) = (context.CancellationToken, ReadStarts(request.Starts));
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var response = new PreviewWeekStartResponse { Now = await WeekStartMessageAsync(ct) };
        var spent = (await lines.AccountsAsync(ct)).Values.ToHashSet();
        var budgets = await db.Budgets.AsNoTracking().Include(b => b.Person).ToListAsync(ct);
        foreach (var budget in budgets.Where(b => spent.Contains(b.Id)).OrderBy(b => b.PersonId is not null).ThenBy(b => b.Person?.CreatedAt).ThenBy(b => b.Id))
        {
            var effect = new WeekStartEffect { BudgetId = budget.Id.ToString(), Now = Figures(await PeriodAsync(budget.Id, BudgetView.Week, clock.Today(), ct)) };
            weekRule.Suppose(then);
            effect.Then = Figures(await PeriodAsync(budget.Id, BudgetView.Week, clock.Today(), ct));
            weekRule.Suppose(null);
            response.Budgets.Add(effect);
        }

        await moment.CommitAsync(ct);
        return response;

        static WeekFigures Figures(BudgetPeriod week)
        {
            var spending = week.Envelopes.Where(e => e.Kind == EnvelopeKind.Spending).ToList();
            var figures = new WeekFigures { From = week.From, To = week.To, BudgetCents = spending.Sum(e => e.BudgetCents), SpentCents = spending.Sum(e => e.SpentCents), LeftCents = spending.Sum(e => e.LeftCents) };
            if (week.SafeToSpend is { } safe && safe.Basis != SafeToSpendBasis.NothingSetUp) figures.SafeCents = safe.SafeCents;
            return figures;
        }
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ChangeWeekStartResponse> ChangeWeekStart(ChangeWeekStartRequest request, ServerCallContext context)
    {
        var (ct, then) = (context.CancellationToken, ReadStarts(request.Starts));
        var person = await current.RequireAsync(ct);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
#pragma warning disable EF1002 // It takes no parameters, and the time is written above.
            await db.Database.ExecuteSqlRawAsync($"SET LOCAL lock_timeout = '{WaitForWriters}'", ct);
#pragma warning restore EF1002
            var now = await weekRule.TakeAsync(ct);
            if (now.Number != request.Number) throw RpcErrors.Precondition("Somebody has just changed this. Look at what would change now, then choose again.");
            if (now.Starts == then) throw RpcErrors.Invalid("starts", $"Your weeks already start on {then}.");
            db.WeekChanges.Add(new() { Number = now.Number + 1, Starts = then, Was = now.Starts, ChangedBy = person.Id, ChangedAt = time.GetUtcNow() });
            changes.Record(RecordTypes.Budget, BudgetEntity.JointId, "week_starts", [new("week_starts", now.Starts.ToString(), then.ToString())]);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception ex) when ((ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            throw RpcErrors.Precondition("A budget is being changed just now. Try again in a moment.");
        }

        return new() { WeekStart = await WeekStartMessageAsync(ct) };
    }

    private async Task<WeekStart> WeekStartMessageAsync(CancellationToken ct)
    {
        var last = await db.WeekChanges.AsNoTracking().OrderByDescending(c => c.Number).FirstOrDefaultAsync(ct);
        return new() { Starts = (last?.Starts ?? DayOfWeek.Monday).ToProto(), Number = (uint)(last?.Number ?? 0), ChangeTime = last?.ChangedAt.ToTimestamp() };
    }

    private static DayOfWeek ReadStarts(Google.Type.DayOfWeek day) => day != Google.Type.DayOfWeek.Unspecified && System.Enum.IsDefined(day) ? day.ToDay() : throw RpcErrors.Invalid("starts", "Choose a day.");
}
