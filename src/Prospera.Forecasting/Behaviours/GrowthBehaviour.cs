using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting
{
    /// <summary>
    /// Something with a value: a home, shares, a car, super. The rate is negative for what loses value. The income is a yearly
    /// yield, paid half on 31 March and half on 30 September into an account, or put back in when there is none.
    /// </summary>
    public sealed record GrowthTerms(int YearlyRateBp, int IncomeYieldBp = 0, Guid? IncomePaidTo = null) : AccountTerms
    {
        internal override IEnumerable<Guid> MovesMoneyWith => IncomePaidTo is { } account ? [account] : [];
    }
}

namespace Prospera.Forecasting.Behaviours
{
    internal sealed class GrowthBehaviour : IAccountBehaviour
    {
        public bool Handles(PlanAccount account) => account.Terms is GrowthTerms;

        public void MoneyIn(DayContext day, PlanAccount account)
        {
            if (day.Date is not ({ Month: 3, Day: 31 } or { Month: 9, Day: 30 })) return;
            var terms = (GrowthTerms)account.Terms!;
            var income = Rates.Portion(Value(day, account), terms.IncomeYieldBp, 2 * 10_000);
            day.Post(EventKind.DividendIn, terms.IncomePaidTo ?? account.Id, income, SourceKind.Account, account.Id, account.ChangeId, account.Name);
        }

        public void Close(DayContext day, PlanAccount account)
        {
            var state = day.State<GrowthState>(account);
            if (Value(day, account) == 0) state.Since = null;
            // What it opened with was there before the start.
            else state.Since ??= account.OpeningCents > 0 && day.Date == day.Plan.Start ? DateOnly.MinValue : day.Date;
            if (!day.IsMonthEnd) return;

            // What was bought during the month grows for the days it has been owned.
            var days = state.Since is { } since ? Math.Min(day.Date.Day, day.Date.DayNumber - since.DayNumber + 1) : 0;
            var growth = Rates.Portion(Value(day, account), (long)((GrowthTerms)account.Terms!).YearlyRateBp * days, 120_000L * day.Date.Day);
            day.Post(EventKind.Growth, account.Id, growth, SourceKind.Account, account.Id, account.ChangeId, account.Name);
        }

        private sealed class GrowthState
        {
            /// <summary>The day it was first worth something; null while it isn't.</summary>
            public DateOnly? Since;
        }

        private static long Value(DayContext day, PlanAccount account) => Math.Max(0, day.Balance(account.Id));
    }
}
