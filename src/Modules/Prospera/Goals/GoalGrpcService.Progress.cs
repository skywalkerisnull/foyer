using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Goals;

public sealed partial class GoalGrpcService
{
    private const int MonthsBack = 12;

    /// <summary>What a goal is measured on: an account's balances, or what an envelope holds.</summary>
    /// <param name="Past">Month ends, then today unless the account is closed or the envelope has stopped.</param>
    /// <param name="Gained">What it gained lately, and over how many days.</param>
    /// <param name="Lowest">An account's lowest balance: on a debt, the most that was owed.</param>
    /// <param name="Ahead">The forecast or the envelope's plan, from each day that changes it.</param>
    /// <param name="Envelope">The envelope, when it is one.</param>
    private sealed record Course(IReadOnlyList<(DateOnly Date, long Cents)> Past, (long Gain, int Days) Gained, long Lowest, IReadOnlyList<(DateOnly Date, long Cents)> Ahead, EnvelopeCourse? Envelope = null)
    {
        /// <summary>The forecast at each month's end, for an account.</summary>
        public IReadOnlyList<(DateOnly Date, long Cents)> MonthEnds { get; init; } = [];

        /// <summary>What was recorded, for an account.</summary>
        public AccountHistory? Account { get; init; }

        /// <summary>What the set aside envelopes hold of the budget that spends from it, for an account.</summary>
        public (Guid BudgetId, long Cents)? SetAside { get; init; }
    }

    [AssistantMayRead]
    public override async Task<ListGoalProgressResponse> ListGoalProgress(ListGoalProgressRequest request, ServerCallContext context)
    {
        var only = request.EnvelopeId.Length == 0 ? (Guid?)null : RpcErrors.ParseId("envelope_id", request.EnvelopeId);
        // One answer is remembered for both, with all of the history, so that a page that asks for less makes the other quick.
        var known = await memory.AskAsync<ListGoalProgressResponse>(db, ("goals", only), async (services, stopping) =>
        {
            var progress = await services.GetRequiredService<GoalGrpcService>().ProgressAsync(only, stopping);
            return () => Task.FromResult(progress);
        }, progress => progress.CalculateSize() * HouseholdMemory.BytesEach, context);
        if (request.WholeHistory) return known;

        var recent = known.Clone();
        var since = MonthEndsBefore(clock.Today(), null).First();
        foreach (var goal in recent.Goals)
        {
            for (var older = goal.History.Count(p => new DateOnly(p.Date.Year, p.Date.Month, p.Date.Day) < since); older > 0; older--) goal.History.RemoveAt(0);
        }

        return recent;
    }

    /// <summary>The caller's transaction makes everything of one moment.</summary>
    private async Task<ListGoalProgressResponse> ProgressAsync(Guid? only, CancellationToken ct)
    {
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
        foreach (var (goal, place, line) in GoalLines.Of(goals, g => g.AccountId ?? g.EnvelopeId, id => kinds.TryGetValue(id, out var kind) && kind.IsDebt(), id => courses[id].Lowest))
        {
            response.Goals.Add(Progress(goal, line, courses[place], today));
        }

        return response;
    }

    private static GoalProgress Progress(GoalEntity goal, GoalLine line, Course course, DateOnly today)
    {
        var progress = new GoalProgress { Goal = ToMessage(goal), IsDebt = line.IsDebt, StartCents = line.IsDebt ? line.Amount(line.Floor) : 0, Status = GoalStatus.Unknown, EnvelopeStops = course.Envelope?.Input.ArchivedFrom.ToProto() };
        progress.RecordedValues = course.Account?.Valued ?? false;
        if (!line.IsDebt && course.SetAside is var (budgetId, held)) (progress.SetAsideBudgetId, progress.SetAsideCents) = (budgetId.ToString(), held);
        progress.History.AddRange(course.Past.Select(p => Point(p.Date, line.Amount(p.Cents))));
        // A closed account has no balance today, and a stopped envelope holds nothing.
        if (course.Past.Count == 0 || course.Past[^1].Date != today) return progress;

        var now = course.Past[^1].Cents;
        (progress.NowCents, progress.ProgressBp) = (line.Amount(now), line.ProgressBp(now));
        if (course.Ahead.Count > 0)
        {
            var (first, shortAgain) = line.Days(now, today, course.Ahead);
            (progress.ReachedDate, progress.ShortAgainDate) = (first.ToProto(), shortAgain.ToProto());
        }

        var reached = line.FirstReached(course.Envelope is null ? course.MonthEnds : course.Ahead);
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
            if (progress.RecordedValues && course.Account!.Gained(today) is var (_, from, to)) (progress.PaceFrom, progress.PaceTo) = (from.ToProto(), to.ToProto());
            progress.PaceDate = line.PaceDate(now, gain, days, today).ToProto();
        }

        // What is there now may be due to go before it is wanted.
        var there = line.IsReached(now);
        if (there && (goal.TargetDate is null || goal.TargetDate <= today || course.Ahead.Count == 0)) progress.Status = GoalStatus.Reached;
        else if (goal.TargetDate is not { } by) progress.Status = course.Ahead.Count > 0 ? GoalStatus.NoDate : GoalStatus.Unknown;
        else if (by <= today) (progress.Status, progress.ShortCents) = (GoalStatus.Behind, line.Goal - now);
        else if (course.Ahead.Count > 0)
        {
            // What there is at the end of that day.
            var then = course.Ahead.LastOrDefault(p => p.Date <= by, (Date: today, Cents: now)).Cents;
            progress.ShortCents = Math.Max(0, line.Goal - then);
            progress.ExtraWeeklyCents = course.Envelope is { } its ? EnvelopePlan.ExtraWeekly(its.Input, progress.ShortCents, today, by, its.Starts) : GoalLine.ExtraWeekly(progress.ShortCents, today, by);
            progress.Status = progress.ShortCents > 0 ? GoalStatus.Behind : there ? GoalStatus.Reached : GoalStatus.OnTrack;
        }

        // To a while after the last thing worth seeing: at least a year, and five when nothing says how long it takes.
        var last = new[] { goal.TargetDate, reached }.Max() ?? today.AddYears(5);
        last = last < today.AddMonths(12) ? today.AddMonths(12) : last.AddMonths(2);
        foreach (var date in MonthEnds(today, last < today.AddYears(GoalLine.YearsAhead) ? last : today.AddYears(GoalLine.YearsAhead)))
        {
            if (progress.PaceKnown) progress.Pace.Add(Point(date, line.Amount(line.AtPace(now, gain, days, date.DayNumber - today.DayNumber))));
            if (course.Envelope is not null) progress.Plan.Add(Point(date, line.Amount(course.Ahead.Last(p => p.Date <= date).Cents)));
            else if (course.MonthEnds.FirstOrDefault(p => p.Date == date) is { Date.Year: > 1 } then) progress.Forecast.Add(Point(date, line.Amount(then.Cents)));
        }

        return progress;
    }

    private async Task<Dictionary<Guid, Course>> CoursesAsync(HashSet<Guid> ids, ForecastView? view, DateOnly today, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var histories = await balances.HistoryAsync(db.Accounts.Where(a => ids.Contains(a.Id)), today, ct);
        var setAside = await budgets.SetAsideAsync(ids, ct);
        var points = view?.Points().Skip(1).ToList() ?? [];
        var places = view?.Accounts.Index().ToDictionary(a => a.Item.Id, a => a.Index) ?? [];
        return histories.ToDictionary(h => h.Key, h =>
        {
            var (id, history) = (h.Key, h.Value);
            var isAhead = places.TryGetValue(id, out var at);
            return new Course(
                [.. MonthEndsBefore(today, history.Days.Count > 0 ? history.Days[0].Date : null).Append(today).Select(day => (day, Cents: history.On(day))).Where(p => p.Cents is not null).Select(p => (p.day, p.Cents!.Value))],
                history.Gained(today) is var (gain, from, to) ? (gain, to.DayNumber - from.DayNumber) : (0, 0), history.Lowest, isAhead ? view!.Closes(id) : [])
            {
                MonthEnds = isAhead ? [.. points.Select(p => (new DateOnly(p.Date.Year, p.Date.Month, p.Date.Day), p.BalancesCents[at]))] : [],
                Account = history,
                SetAside = setAside.TryGetValue(id, out var held) ? held : null,
            };
        });
    }

    /// <summary>The same for envelopes, from the ledger and the bills that the budget pages go by.</summary>
    private async Task<IReadOnlyDictionary<Guid, Course>> EnvelopeCoursesAsync(IReadOnlyCollection<Guid> ids, DateOnly today, CancellationToken ct)
    {
        var first = await db.Envelopes.Where(e => ids.Contains(e.Id)).MinAsync(e => (DateOnly?)e.StartWeek, ct);
        var starts = (await weekRule.ReadAsync(ct)).Starts;
        var (ends, until) = (MonthEndsBefore(today, first).ToList(), today.AddYears(GoalLine.YearsAhead).AddMonths(1));
        return (await budgets.CoursesAsync(ids, [.. ends, EnvelopePlan.PaceFrom(today, starts)], until, ct)).ToDictionary(c => c.Key, c =>
        {
            var (envelope, input) = (c.Value, c.Value.Input);
            var past = ends.Where(end => end >= input.StartWeek && !(input.ArchivedFrom <= end)).Select(end => (end, EnvelopeLedger.Recorded(input, end))).ToList();
            if (!(input.ArchivedFrom <= today)) past.Add((today, envelope.LeftCents));
            return new Course(
                past, input.StartWeek <= today ? EnvelopePlan.Gained(input, envelope.LeftCents, today, starts) : (0, 0), 0, EnvelopePlan.Steps(input, envelope.PlannedCents, today, starts, until, envelope.Bills), envelope);
        });
    }

    /// <summary>The last twelve month ends before today, or all since a day.</summary>
    private static IEnumerable<DateOnly> MonthEndsBefore(DateOnly today, DateOnly? since)
    {
        var back = since is { } first ? Math.Max(0, (today.Year - first.Year) * 12 + today.Month - first.Month) : MonthsBack;
        return Enumerable.Range(0, back).Select(i => new DateOnly(today.Year, today.Month, 1).AddMonths(i - back + 1).AddDays(-1));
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
