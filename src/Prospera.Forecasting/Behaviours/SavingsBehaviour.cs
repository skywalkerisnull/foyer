using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting
{
    public enum BonusRule { Never, Always, WhenBalanceGrew }

    /// <summary>A savings account. The bonus rate is on top of the base rate, for the months its rule allows.</summary>
    public sealed record SavingsTerms(IReadOnlyList<RateStep> BaseRates, int BonusBp = 0, BonusRule Bonus = BonusRule.Never) : AccountTerms;
}

namespace Prospera.Forecasting.Behaviours
{
    /// <summary>Savings interest: it accrues daily and is paid at the close of the month's last day, that day's included.</summary>
    internal sealed class SavingsBehaviour : IAccountBehaviour
    {
        /// <summary>An offset account earns nothing itself, whatever its terms say.</summary>
        public bool Handles(PlanAccount account) => account is { Terms: SavingsTerms, Type: not AccountType.Offset };

        public void StartOfDay(DayContext day, PlanAccount account)
        {
            var state = day.State<SavingsState>(account);
            var (rate, step, shift) = RateOn(day.Plan, account, day.Date);
            state.RateBp = rate;
            if (state.Opened is null)
            {
                // Interest was last paid at the close of the month before, that day's included. What has accrued since is still to come.
                var (balance, days) = (day.Balance(account.Id), Math.Max(0, day.DaysSinceLast(31) - 1));
                state.Opened = balance;
                state.Base = Rates.Accrue(Math.Max(0, balance), RateOn(day.Records, day.Recorded(account), day.Date).RateBp) * days;
                state.Bonus = Rates.Accrue(Math.Max(0, balance), ((SavingsTerms)account.Terms!).BonusBp) * days;
            }

            state.ChangeId = step?.ChangeId is not null && !(step.From < shift.From) ? step.ChangeId : shift.ChangeId ?? account.ChangeId;
        }

        public void Close(DayContext day, PlanAccount account)
        {
            var (terms, state, balance) = ((SavingsTerms)account.Terms!, day.State<SavingsState>(account), day.Balance(account.Id));
            state.Base += Rates.Accrue(Math.Max(0, balance), state.RateBp);
            state.Bonus += Rates.Accrue(Math.Max(0, balance), terms.BonusBp);
            if (!day.IsMonthEnd) return;

            var bonus = terms.Bonus == BonusRule.Always || (terms.Bonus == BonusRule.WhenBalanceGrew && balance > state.Opened);
            day.Post(EventKind.InterestEarned, account.Id, Rates.Interest(state.Base + (bonus ? state.Bonus : 0)),
                SourceKind.Account, account.Id, state.ChangeId, account.Name);
            (state.Base, state.Bonus, state.Opened) = (0, 0, day.Balance(account.Id));
        }

        private static (int RateBp, RateStep? Step, Shifted Shift) RateOn(Plan plan, PlanAccount account, DateOnly date)
        {
            var step = ((SavingsTerms)account.Terms!).BaseRates.RateOn(date);
            var shift = plan.Assumptions.RateShifts.ShiftOn(date, RateScope.Savings, step);
            return (Math.Max(0, (step?.RateBp ?? 0) + shift.DeltaBp), step, shift);
        }

        private sealed class SavingsState
        {
            /// <summary>The balance the month opened with.</summary>
            public long? Opened;
            public int RateBp;
            public Guid? ChangeId;
            public long Base;
            public long Bonus;
        }
    }
}
