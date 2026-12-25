using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Goals;

public sealed partial class GoalGrpcService
{
    private const int MonthsBack = 12;
    private const int PaceMonths = 3;

    /// <summary>What a goal is measured on: an account's balances, or what an envelope holds.</summary>
    /// <param name="Past">Month ends, then today unless the account is closed or the envelope has stopped.</param>
    /// <param name="Gained">What it gained lately, and over how many days.</param>
    /// <param name="First">An account's first balance.</param>
    /// <param name="Ahead">The forecast at each month's end, or the envelope's plan from each day that changes it.</param>
    /// <param name="Envelope">The envelope, when it is one.</param>
    private sealed record Course(IReadOnlyList<(DateOnly Date, long Cents)> Past, (long Gain, int Days) Gained, long First, IReadOnlyList<(DateOnly Date, long Cents)> Ahead, EnvelopeCourse? Envelope = null);

    public override async Task<ListGoalProgressResponse> ListGoalProgress(ListGoalProgressRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var only = request.EnvelopeId.Length == 0 ? (Guid?)null : RpcErrors.ParseId("envelope_id", request.EnvelopeId);
        var goals = await db.Goals.AsNoTracking().Where(g => only == null || g.EnvelopeId == only).OrderBy(g => g.Position).ToListAsync(ct);
        var response = new ListGoalProgressResponse();
        if (goals.Count == 0) return response;

        var today = clock.Today();
        var ids = goals.Select(g => g.AccountId).OfType<Guid>().ToHashSet();
        var kinds = await db.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Kind, ct);
        ForecastView? view = null;
        try
        {
            // Only an account's goals are held against it.
            if (ids.Count > 0) view = new ForecastView((await runner.RunAsync(GoalLine.YearsAhead, Array.Empty<Guid>(), ct)).Result, null);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.FailedPrecondition)
        {
            response.ForecastRefused = ex.Status.Detail;
        }

        var courses = await CoursesAsync(ids, view, today, ct);
        foreach (var (id, course) in await EnvelopeCoursesAsync([.. goals.Select(g => g.EnvelopeId).OfType<Guid>().Distinct()], today, ct)) courses[id] = course;
        var taken = new Dictionary<Guid, long>();
        foreach (var goal in goals)
        {
            var place = goal.AccountId ?? goal.EnvelopeId!.Value;
            var isDebt = goal.AccountId is { } account && kinds[account].IsDebt();
            var floor = isDebt ? courses[place].First : taken.GetValueOrDefault(place);
            var line = new GoalLine(floor, isDebt ? -goal.TargetCents : floor + goal.TargetCents, isDebt);
            if (!isDebt) taken[place] = line.Goal;
            response.Goals.Add(Progress(goal, line, courses[place], today));
        }

        return response;
    }

    private static GoalProgress Progress(GoalEntity goal, GoalLine line, Course course, DateOnly today)
    {
        var progress = new GoalProgress { Goal = ToMessage(goal), IsDebt = line.IsDebt, StartCents = line.IsDebt ? line.Amount(line.Floor) : 0, Status = GoalStatus.Unknown, EnvelopeStops = course.Envelope?.Input.ArchivedFrom.ToProto() };
        progress.History.AddRange(course.Past.Select(p => Point(p.Date, line.Amount(p.Cents))));
        // A closed account has no balance today, and a stopped envelope holds nothing.
        if (course.Past.Count == 0 || course.Past[^1].Date != today) return progress;

        var now = course.Past[^1].Cents;
        (progress.NowCents, progress.ProgressBp) = (line.Amount(now), line.ProgressBp(now));
        DateOnly? reached = null;
        if (course.Ahead.Count > 0 && course.Ahead.FirstOrDefault(p => line.IsReached(p.Cents)) is { Date.Year: > 1 } first) reached = first.Date;
        if (course.Envelope is { } envelope)
        {
            (progress.PlanDate, progress.OverCents) = (reached.ToProto(), Math.Max(0, -now));
            (progress.NotGivenAJobKnown, progress.NotGivenAJobCents) = (envelope.NotGivenAJobCents is not null, envelope.NotGivenAJobCents ?? 0);
        }
        else progress.ForecastDate = reached.ToProto();

        var (gain, days) = course.Gained;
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
            // What the forecast has at the last month end by then, or the plan on the day. Before the first, it is today's.
            var then = course.Ahead.LastOrDefault(p => p.Date <= by, (Date: today, Cents: now)).Cents;
            progress.ShortCents = Math.Max(0, line.Goal - then);
            progress.ExtraWeeklyCents = course.Envelope is { } its ? EnvelopePlan.ExtraWeekly(its.Input, progress.ShortCents, today, by) : GoalLine.ExtraWeekly(progress.ShortCents, today, by);
            progress.Status = progress.ShortCents == 0 ? GoalStatus.OnTrack : GoalStatus.Behind;
        }

        // To a while after the last thing worth seeing: at least a year, and five when nothing says how long it takes.
        var last = new[] { goal.TargetDate, reached }.Max() ?? today.AddYears(5);
        last = last < today.AddMonths(12) ? today.AddMonths(12) : last.AddMonths(2);
        foreach (var date in MonthEnds(today, last < today.AddYears(GoalLine.YearsAhead) ? last : today.AddYears(GoalLine.YearsAhead)))
        {
            if (progress.PaceKnown) progress.Pace.Add(Point(date, line.Amount(line.AtPace(now, gain, days, date.DayNumber - today.DayNumber))));
            if (course.Envelope is not null) progress.Plan.Add(Point(date, line.Amount(course.Ahead.Last(p => p.Date <= date).Cents)));
            else if (course.Ahead.FirstOrDefault(p => p.Date == date) is { Date.Year: > 1 } then) progress.Forecast.Add(Point(date, line.Amount(then.Cents)));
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

        var past = ids.ToDictionary(id => id, _ => new List<(DateOnly, long)>());
        foreach (var date in MonthEndsBefore(today).Append(today))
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
            var before = then.TryGetValue(id, out var earlier) ? (paceFrom, earlier.Cents) : first;
            return new Course(
                past[id], before is var (from, cents) && past[id].Count > 0 ? (past[id][^1].Item2 - cents, today.DayNumber - from.DayNumber) : (0, 0), first?.Item2 ?? 0,
                places.TryGetValue(id, out var at) ? [.. points.Select(p => (new DateOnly(p.Date.Year, p.Date.Month, p.Date.Day), p.BalancesCents[at]))] : []);
        });
    }

    /// <summary>The same for envelopes, from the ledger and the bills that the budget pages go by.</summary>
    private async Task<IReadOnlyDictionary<Guid, Course>> EnvelopeCoursesAsync(IReadOnlyCollection<Guid> ids, DateOnly today, CancellationToken ct)
    {
        var (ends, until) = (MonthEndsBefore(today).ToList(), today.AddYears(GoalLine.YearsAhead).AddMonths(1));
        return (await budgets.CoursesAsync(ids, [.. ends, EnvelopePlan.PaceFrom(today)], until, ct)).ToDictionary(c => c.Key, c =>
        {
            var (envelope, input) = (c.Value, c.Value.Input);
            var past = ends.Where(end => end >= input.StartWeek && !(input.ArchivedFrom <= end)).Select(end => (end, EnvelopeLedger.Recorded(input, end))).ToList();
            if (!(input.ArchivedFrom <= today)) past.Add((today, envelope.LeftCents));
            return new Course(
                past, input.StartWeek <= today ? EnvelopePlan.Gained(input, envelope.LeftCents, today) : (0, 0), 0, EnvelopePlan.Steps(input, envelope.PlannedCents, today, until, envelope.Bills), envelope);
        });
    }

    private static IEnumerable<DateOnly> MonthEndsBefore(DateOnly today) =>
        Enumerable.Range(0, MonthsBack).Select(i => new DateOnly(today.Year, today.Month, 1).AddMonths(i - MonthsBack + 1).AddDays(-1));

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
