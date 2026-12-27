using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Accounts;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Goals;

/// <summary>Where each goal lies on its account, and when a forecast has it.</summary>
internal static class GoalLines
{
    /// <summary>The account whose balance a goal is measured on; null for one that isn't on an account.</summary>
    private static Guid? AccountOf(GoalEntity goal) => goal.AccountId;

    /// <summary>Goals that save in the same account or envelope fill in order: each begins where the one before is reached. One without a place is left out.</summary>
    /// <param name="goals">In their order.</param>
    /// <param name="placeOf">The account or envelope a goal is measured on.</param>
    /// <param name="mostOwed">A debt's lowest balance, which progress counts from.</param>
    public static IEnumerable<(GoalEntity Goal, Guid Place, GoalLine Line)> Of(IEnumerable<GoalEntity> goals, Func<GoalEntity, Guid?> placeOf, Func<Guid, bool> isDebt, Func<Guid, long> mostOwed)
    {
        var taken = new Dictionary<Guid, long>();
        foreach (var goal in goals)
        {
            if (placeOf(goal) is not { } place) continue;
            var debt = isDebt(place);
            var floor = debt ? mostOwed(place) : taken.GetValueOrDefault(place);
            var line = new GoalLine(floor, debt ? -goal.TargetCents : floor + goal.TargetCents, debt);
            if (!debt) taken[place] = line.Goal;
            yield return (goal, place, line);
        }
    }

    /// <summary>When a forecast for the household has each goal, by the same month ends as the goals page, up to ten years ahead. Whether it is in time goes by the day itself, as there.</summary>
    public static IEnumerable<GoalAhead> Ahead(IReadOnlyList<GoalEntity> goals, RunForecastResponse run, ForecastResult result)
    {
        var places = run.Accounts.Index().ToDictionary(a => Guid.Parse(a.Item.Id), a => a.Index);
        var known = goals.Where(g => AccountOf(g) is { } id && places.ContainsKey(id));
        // Where a debt began is only for its progress.
        var lines = Of(known, AccountOf, id => run.Accounts[places[id]].Kind.IsDebt(), _ => 0).ToDictionary(l => l.Goal.Id);
        var furthest = Day(run.Start).AddYears(GoalLine.YearsAhead);
        var last = new DateOnly(furthest.Year, furthest.Month, DateTime.DaysInMonth(furthest.Year, furthest.Month));
        var points = run.Points.Select(p => (Date: Day(p.Date), Point: p)).TakeWhile(p => p.Date <= last).ToList();
        foreach (var goal in goals)
        {
            var ahead = new GoalAhead { GoalId = goal.Id.ToString(), Name = goal.Name, WantedBy = goal.TargetDate.ToProto(), InForecast = lines.ContainsKey(goal.Id), OnEnvelope = AccountOf(goal) is null };
            if (ahead.InForecast)
            {
                var (_, account, line) = lines[goal.Id];
                var balances = points.ConvertAll(p => (p.Date, Cents: p.Point.BalancesCents[places[account]]));
                var reached = balances.FindIndex(b => line.IsReached(b.Cents));
                var gone = reached < 0 ? -1 : balances.FindIndex(reached, b => !line.IsReached(b.Cents));
                var back = gone < 0 ? -1 : balances.FindIndex(gone, b => line.IsReached(b.Cents));
                ahead.Kept = balances.Count > 0 && line.IsReached(balances[^1].Cents);
                ahead.InTime = goal.TargetDate is { } by && line.IsReached(result.BalanceOn(account, by));
                (ahead.ReachedOn, ahead.ShortAgainOn, ahead.BackOn) = (On(reached), On(gone), On(back));

                Google.Type.Date? On(int at) => at < 0 ? null : balances[at].Date.ToProto();
            }

            yield return ahead;
        }

        static DateOnly Day(Google.Type.Date date) => new(date.Year, date.Month, date.Day);
    }
}
