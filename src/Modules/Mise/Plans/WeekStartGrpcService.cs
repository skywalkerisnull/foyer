using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;
using Npgsql;

namespace Mise.Server.Plans;

/// <summary>Which day weeks start on, and changing it (<see cref="WeekChange"/>).</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed class WeekStartGrpcService(MiseDbContext db, WeekRule rule, TimeProvider clock, IZones zones, IPeople foyer) : WeekStartService.WeekStartServiceBase
{
    /// <summary>Longer than a date is ever from another, so nothing meets on the way.</summary>
    private const int FarAway = 1_000_000;

    public override async Task<GetWeekStartResponse> GetWeekStart(GetWeekStartRequest request, ServerCallContext context)
    {
        var now = await rule.ReadAsync(db, context.CancellationToken);
        var at = await db.WeekChanges.Where(c => c.Number == now.Number).Select(c => (DateTimeOffset?)c.ChangedAt).FirstOrDefaultAsync(context.CancellationToken);
        return new() { Starts = now.Starts.ToString(), Number = now.Number, ChangeTime = at?.ToTimestamp() };
    }

    [Authorize(Policy = MisePolicies.Adult), Authorize(Policy = MisePolicies.Plan)]
    public override async Task<PreviewWeekStartResponse> PreviewWeekStart(PreviewWeekStartRequest request, ServerCallContext context)
    {
        var (to, ct) = (Day(request.Starts), context.CancellationToken);
        var work = await WorkAsync(await rule.ReadAsync(db, ct), to, ct);
        var shift = WeekChange.Shift(work.Now.Starts, to);
        var response = new PreviewWeekStartResponse { Starts = to.ToString(), Now = work.Now.Starts.ToString(), Number = work.Now.Number, Refused = work.Refused ?? "", PutsBack = work.Last?.Was == to };
        if (work.Now.Starts == to) return response;

        var ticks = await db.ShoppingChecks.GroupBy(c => c.WeekStart).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var sent = await db.ColesSends.GroupBy(s => s.WeekStart).Select(g => new { g.Key, Count = g.Sum(s => s.Quantity) }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var shopped = (await ShoppedMarks.ReadAsync(db, null, ct)).Keys;
        response.Begun.AddRange(Showing(work, shift).Select(w => new BegunList
        {
            WeekStart = Weeks.ToText(w), Becomes = Weeks.ToText(w.AddDays(shift)), Ticks = ticks.GetValueOrDefault(w), PacksSent = sent.GetValueOrDefault(w), Shopped = shopped.Contains(w),
        }));
        var counts = work.Meals.Where(m => m.Counts && m.Date >= Today).Select(m => m.Id).ToHashSet();
        var moving = work.Moved.Where(m => counts.Contains(m.Id) && !(work.Begun.ContainsKey(m.Before) && m.Given == m.Before.AddDays(shift))).ToList();
        response.MealsMoving = moving.Count;
        response.MealsJoining = moving.Count(m => work.Begun.ContainsKey(m.Given.AddDays(-shift)));
        return response;
    }

    [Authorize(Policy = MisePolicies.Adult), Authorize(Policy = MisePolicies.Plan)]
    public override async Task<ChangeWeekStartResponse> ChangeWeekStart(ChangeWeekStartRequest request, ServerCallContext context)
    {
        var (to, ct) = (Day(request.Starts), context.CancellationToken);
        var user = context.GetHttpContext().User;
        var by = user.FindFirst("sub")?.Value ?? user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "";
        var byPerson = (await foyer.MeAsync(user, ct))?.Id;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.WaitAtMostAsync(TimeSpan.FromSeconds(5), ct);
            var now = await rule.TakeAsync(db, ct);
            if (now.Number != request.Number) throw RpcErrors.FailedPrecondition("Somebody has just changed this. Look at what would happen now, then choose again.");
            var work = await WorkAsync(now, to, ct);
            if (work.Refused is { } refused) throw RpcErrors.FailedPrecondition(refused);

            var shift = WeekChange.Shift(now.Starts, to);
            if (Showing(work, shift).Any(w => !request.Begun.Contains(Weeks.ToText(w))))
                throw RpcErrors.FailedPrecondition("A list has been begun since you looked. Look at what would happen now, then choose again.");
            // Away and back: a row whose date isn't a week's first day could land on one that hasn't moved yet.
            foreach (var days in new[] { FarAway, shift - FarAway })
            {
                await db.ShoppingChecks.ExecuteUpdateAsync(u => u.SetProperty(c => c.WeekStart, c => c.WeekStart.AddDays(days)), ct);
                await db.ShoppedWeeks.ExecuteUpdateAsync(u => u.SetProperty(w => w.WeekStart, w => w.WeekStart.AddDays(days)), ct);
                await db.ColesSends.ExecuteUpdateAsync(u => u.SetProperty(s => s.WeekStart, s => s.WeekStart.AddDays(days)), ct);
            }

            // What's ticked and sent now goes with its meals (ADR-0018); only a mark is a week's.
            await db.ShoppingStarts.Where(s => s.WeekStart != null).ExecuteUpdateAsync(u => u.SetProperty(s => s.WeekStart, s => s.WeekStart!.Value.AddDays(shift)), ct);

            // One removed since it was read is gone; the others are held, so they stay until they've moved.
            Guid[] ids = [.. work.Moved.Select(m => m.Id)];
            var there = (await db.MealEntries.Where(m => ids.Contains(m.Id)).OrderBy(m => m.Id).ForNoKeyUpdate().Select(m => m.Id).ToListAsync(ct)).ToHashSet();
            await db.WeekChangeMeals.ExecuteDeleteAsync(ct);
            await db.BulkInsertAsync(work.Moved.Where(m => there.Contains(m.Id)).Select(m => new WeekChangeMealEntity { EntryId = m.Id, Date = m.Date, Before = m.Before, Given = m.Given }), ct);
            await db.MealEntries.Join(db.WeekChangeMeals, m => m.Id, w => w.EntryId, (meal, moved) => new { meal, moved })
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.meal.ShoppingWeek, x => x.moved.Given), ct);

            await db.BulkInsertAsync([new WeekChangeEntity { Number = now.Number + 1, Starts = (short)to, Was = (short)now.Starts, PutBack = work.Last?.Was == to, ChangedBy = by, ChangedByPersonId = byPerson, ChangedAt = clock.GetUtcNow() }], ct);
            await tx.CommitAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            throw RpcErrors.FailedPrecondition("Someone is sending to Coles or changing the plan just now. Try again in a moment.");
        }

        var changed = await rule.ReadAsync(db, ct);
        return new() { Starts = changed.Starts.ToString(), Number = changed.Number };
    }

    /// <summary>The begun lists a person is told of: this week's and later ones, and an old one that would be.</summary>
    private IEnumerable<DateOnly> Showing(Working work, int shift) => work.Begun.Keys.Where(w => WeekChange.Until(w, shift) >= Today).Order();

    private DateOnly Today => Weeks.Today(clock, zones);

    private sealed record Working(WeekRule.InForce Now, WeekChange.Last? Last, IReadOnlyList<WeekChange.Meal> Meals, IReadOnlyDictionary<DateOnly, WeekChange.Used> Begun, IReadOnlyList<WeekChange.Moved> Moved, string? Refused);

    private async Task<Working> WorkAsync(WeekRule.InForce now, DayOfWeek to, CancellationToken ct)
    {
        var planned = (short)MealEntryStatus.Planned;
        var meals = await db.MealEntries.Select(m => new WeekChange.Meal(m.Id, m.CookAheadOn ?? m.Date, m.ShoppingWeek, m.Status == planned && m.WithEntryId == null)).ToListAsync(ct);
        var used = await db.ShoppingChecks.Select(c => new { c.WeekStart, At = c.CheckedAt }).Concat(db.ShoppedWeeks.Select(w => new { w.WeekStart, At = w.ShoppedAt })).Concat(db.ColesSends.Select(s => new { s.WeekStart, At = s.SentAt }))
            .Concat(db.ShoppingStarts.Where(s => s.WeekStart != null && s.Kind == ShoppingStartEntity.Done && s.UndoneAt == null).Select(s => new { WeekStart = s.WeekStart!.Value, s.At }))
            .GroupBy(u => u.WeekStart).Select(g => new { g.Key, First = g.Min(u => u.At), Last = g.Max(u => u.At) }).ToListAsync(ct);
        var begun = used.ToDictionary(u => u.Key, u => new WeekChange.Used(u.First, u.Last));

        WeekChange.Last? last = null;
        if (await db.WeekChanges.AsNoTracking().FirstOrDefaultAsync(c => c.Number == now.Number, ct) is { } change)
        {
            var kept = await db.WeekChangeMeals.Select(m => new WeekChange.Moved(m.EntryId, m.Date, m.Before, m.Given)).ToDictionaryAsync(m => m.Id, ct);
            last = new((DayOfWeek)change.Was, change.ChangedAt, kept);
        }

        var refused = now.Starts == to ? $"Your weeks already start on {to}."
            : WeekChange.InTheWay(begun, now.Starts, to, last, Today) is { } list
                ? $"The list for {Web.PlanView.WeekRange(list)} was begun before the last change, so for now weeks can only go back to {last!.Was}. After {WeekChange.Until(list, WeekChange.Shift(now.Starts, to)).ToString("d MMMM", CultureInfo.GetCultureInfo("en-AU"))} they can start on {to}."
                : null;
        return new(now, last, meals, begun, now.Starts == to ? [] : WeekChange.Work(meals, begun, now.Starts, to, last), refused);
    }

    private static DayOfWeek Day(string starts) =>
        MiseSettings.WeekStarts.Read(starts) is { } day ? System.Enum.Parse<DayOfWeek>(day) : throw RpcErrors.Invalid("starts", "Give a day's name, such as Monday.");
}
