using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Goals;

public sealed partial class GoalGrpcService
{
    private const int MonthsBack = 12;
    private const int PaceMonths = 3;

    /// <summary>An account's balances: known ones by date, the first there ever was, and the forecast's.</summary>
    private sealed record Course(IReadOnlyList<(DateOnly Date, long Cents)> Past, (DateOnly Date, long Cents)? Before, long First, IReadOnlyList<(DateOnly Date, long Cents)> Ahead);

    public override async Task<ListGoalProgressResponse> ListGoalProgress(ListGoalProgressRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var goals = await db.Goals.AsNoTracking().OrderBy(g => g.Position).ToListAsync(ct);
        var response = new ListGoalProgressResponse();
        if (goals.Count == 0) return response;

        var today = clock.Today();
        var ids = goals.Select(g => g.AccountId).ToHashSet();
        var kinds = await db.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Kind, ct);
        ForecastView? view = null;
        try
        {
            view = new ForecastView((await runner.RunAsync(GoalLine.YearsAhead, Array.Empty<Guid>(), ct)).Result, null);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.FailedPrecondition)
        {
            response.ForecastRefused = ex.Status.Detail;
        }

        var courses = await CoursesAsync(ids, view, today, ct);
        var taken = new Dictionary<Guid, long>();
        foreach (var goal in goals)
        {
            var isDebt = kinds[goal.AccountId].IsDebt();
            var floor = isDebt ? courses[goal.AccountId].First : taken.GetValueOrDefault(goal.AccountId);
            var line = new GoalLine(floor, isDebt ? -goal.TargetCents : floor + goal.TargetCents, isDebt);
            if (!isDebt) taken[goal.AccountId] = line.Goal;
            response.Goals.Add(Progress(goal, line, courses[goal.AccountId], today));
        }

        return response;
    }

    private static GoalProgress Progress(GoalEntity goal, GoalLine line, Course course, DateOnly today)
    {
        var progress = new GoalProgress { Goal = ToMessage(goal), IsDebt = line.IsDebt, StartCents = line.IsDebt ? line.Amount(line.Floor) : 0, Status = GoalStatus.Unknown };
        progress.History.AddRange(course.Past.Select(p => Point(p.Date, line.Amount(p.Cents))));
        // A closed account has no balance today.
        if (course.Past.Count == 0 || course.Past[^1].Date != today) return progress;

        var now = course.Past[^1].Cents;
        (progress.NowCents, progress.ProgressBp) = (line.Amount(now), line.ProgressBp(now));
        DateOnly? reached = null;
        if (course.Ahead.Count > 0 && course.Ahead.FirstOrDefault(p => line.IsReached(p.Cents)) is { Date.Year: > 1 } first) reached = first.Date;
        progress.ForecastDate = reached.ToProto();

        var (gain, days) = course.Before is { } before ? (now - before.Cents, today.DayNumber - before.Date.DayNumber) : (0, 0);
        if (progress.PaceKnown = days >= GoalLine.LeastDays)
        {
            progress.PaceMonthlyCents = GoalLine.Monthly(gain, days);
            progress.PaceDate = line.PaceDate(now, gain, days, today).ToProto();
        }

        if (line.IsReached(now)) progress.Status = GoalStatus.Reached;
        else if (goal.TargetDate is not { } by) progress.Status = course.Ahead.Count > 0 ? GoalStatus.NoDate : GoalStatus.Unknown;
        else if (by <= today) (progress.Status, progress.ShortCents) = (GoalStatus.Behind, line.Goal - now);
        else if (course.Ahead.Count > 0)
        {
            // What the forecast has at the last month end by then. Before the first, it is today's.
            var then = course.Ahead.LastOrDefault(p => p.Date <= by, (Date: today, Cents: now)).Cents;
            progress.ShortCents = Math.Max(0, line.Goal - then);
            progress.ExtraWeeklyCents = GoalLine.ExtraWeekly(progress.ShortCents, today, by);
            progress.Status = progress.ShortCents == 0 ? GoalStatus.OnTrack : GoalStatus.Behind;
        }

        // To a while after the last thing worth seeing: at least a year, and five when nothing says how long it takes.
        var last = new[] { goal.TargetDate, reached }.Max() ?? today.AddYears(5);
        last = last < today.AddMonths(12) ? today.AddMonths(12) : last.AddMonths(2);
        foreach (var date in MonthEnds(today, last < today.AddYears(GoalLine.YearsAhead) ? last : today.AddYears(GoalLine.YearsAhead)))
        {
            if (progress.PaceKnown) progress.Pace.Add(Point(date, line.Amount(line.AtPace(now, gain, days, date.DayNumber - today.DayNumber))));
            if (course.Ahead.FirstOrDefault(p => p.Date == date) is { Date.Year: > 1 } then) progress.Forecast.Add(Point(date, line.Amount(then.Cents)));
        }

        return progress;
    }

    private async Task<Dictionary<Guid, Course>> CoursesAsync(HashSet<Guid> ids, ForecastView? view, DateOnly today, CancellationToken ct)
    {
        var accounts = db.Accounts.Where(a => ids.Contains(a.Id));
        var firsts = await accounts.Where(a => a.Source == BalanceSource.Transactions).Select(a => new { a.Id, Date = a.OpeningDate, Cents = a.OpeningBalanceCents }).ToDictionaryAsync(a => a.Id, a => (a.Date, a.Cents), ct);
        foreach (var value in await accounts.Where(a => a.Source == BalanceSource.Values).SelectMany(a => db.RecordedValues.Where(v => v.AccountId == a.Id).OrderBy(v => v.Date).Take(1)).ToListAsync(ct))
        {
            firsts[value.AccountId] = (value.Date, value.AmountCents);
        }

        var month = new DateOnly(today.Year, today.Month, 1);
        var past = ids.ToDictionary(id => id, _ => new List<(DateOnly, long)>());
        foreach (var date in Enumerable.Range(0, MonthsBack).Select(i => month.AddMonths(i - MonthsBack + 1).AddDays(-1)).Append(today))
        {
            foreach (var (id, balance) in await balances.DetailAsync(accounts, date, ct)) past[id].Add((date, balance.Cents));
        }

        var paceFrom = today.AddMonths(-PaceMonths);
        var then = await balances.DetailAsync(accounts, paceFrom, ct);
        var points = view?.Points().Skip(1).ToList() ?? [];
        var places = view?.Accounts.Index().ToDictionary(a => a.Item.Id, a => a.Index) ?? [];
        return ids.ToDictionary(id => id, id =>
        {
            var first = firsts.TryGetValue(id, out var known) ? known : ((DateOnly, long)?)null;
            return new Course(
                past[id], then.TryGetValue(id, out var earlier) ? (paceFrom, earlier.Cents) : first, first?.Item2 ?? 0,
                places.TryGetValue(id, out var at) ? [.. points.Select(p => (new DateOnly(p.Date.Year, p.Date.Month, p.Date.Day), p.BalancesCents[at]))] : []);
        });
    }

    /// <summary>Each month's last day after a day, up to the first that is at or after another.</summary>
    private static IEnumerable<DateOnly> MonthEnds(DateOnly after, DateOnly to)
    {
        for (var month = new DateOnly(after.Year, after.Month, 1); ; month = month.AddMonths(1))
        {
            var end = month.AddMonths(1).AddDays(-1);
            if (end > after) yield return end;
            if (end >= to) yield break;
        }
    }

    private static GoalPoint Point(DateOnly date, long cents) => new() { Date = date.ToProto(), AmountCents = cents };
}
