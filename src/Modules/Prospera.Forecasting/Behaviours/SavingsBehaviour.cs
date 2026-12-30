using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting
{
    public enum BonusRule { Never, Always, WhenBalanceGrew }

    /// <summary>A savings account. The bonus rate is on top of the base rate, for the months its rule allows.</summary>
    /// <param name="Unpaid">The times whose nights it is paid nothing for, such as while it is a loan's offset. Null for none.</param>
    public sealed record SavingsTerms(IReadOnlyList<RateStep> BaseRates, int BonusBp = 0, BonusRule Bonus = BonusRule.Never, IReadOnlyList<DaySpan>? Unpaid = null) : AccountTerms
    {
        public bool IsPaidFor(DateOnly night) => Unpaid?.Any(u => u.Has(night)) != true;
    }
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
            if (state.Opened is null && day.Recorded(account).Known is { } known) CatchUp(day, day.Recorded(account), known, state);
            else if (state.Opened is null)
            {
                // Interest was last paid at the close of the month before, that day's included. What has accrued since is still to come.
                var (balance, terms) = (day.Balance(account.Id), (SavingsTerms)account.Terms!);
                var days = Enumerable.Range(1, Math.Max(0, day.DaysSinceLast(31) - 1)).Count(before => terms.IsPaidFor(day.Date.AddDays(-before)));
                state.Opened = balance;
                state.Base = Rates.Accrue(Math.Max(0, balance), RateOn(day.Records, day.Recorded(account), day.Date).RateBp) * days;
                state.Bonus = Rates.Accrue(Math.Max(0, balance), terms.BonusBp) * days;
            }

            state.ChangeId = step?.ChangeId is not null && !(step.From < shift.From) ? step.ChangeId : shift.ChangeId ?? account.ChangeId;
        }

        /// <summary>What the records lack of the interest from before the start, at the terms that were recorded.</summary>
        private static void CatchUp(DayContext day, PlanAccount recorded, Known known, SavingsState state)
        {
            var (terms, balance, paid) = ((SavingsTerms)recorded.Terms!, day.Balance(recorded.Id), new List<long>());
            var through = known.Through < day.Date ? known.Through : day.Date;
            state.Opened = balance + known.Since(DayContext.LastOnOrBefore(through, 31));
            var nights = InterestCatchUp.Of(day.Date, known, 31, atClose: true, more => Math.Max(0, balance + more), (on, saved, more) =>
            {
                paid.Add(Interest(terms, Rates.Accrue(saved, RateOn(day.Records, recorded, on).RateBp), Rates.Accrue(saved, terms.BonusBp), balance + more, state.Opened.Value));
                state.Opened = balance + more + paid[^1];
                return paid[^1];
            }, terms.IsPaidFor);
            state.Base = Rates.Accrue(nights, RateOn(day.Records, recorded, day.Date).RateBp);
            state.Bonus = Rates.Accrue(nights, terms.BonusBp);
            foreach (var cents in paid) day.Post(EventKind.InterestEarned, recorded.Id, cents, SourceKind.Account, recorded.Id, recorded.ChangeId, recorded.Name);
        }

        /// <summary>A month's interest, with the bonus when its rule allows.</summary>
        private static long Interest(SavingsTerms terms, long units, long bonusUnits, long balance, long opened)
        {
            var bonus = terms.Bonus == BonusRule.Always || (terms.Bonus == BonusRule.WhenBalanceGrew && balance > opened);
            return Rates.Interest(units + (bonus ? bonusUnits : 0));
        }

        public void Close(DayContext day, PlanAccount account)
        {
            var (terms, state, balance) = ((SavingsTerms)account.Terms!, day.State<SavingsState>(account), day.Balance(account.Id));
            if (terms.IsPaidFor(day.Date))
            {
                state.Base += Rates.Accrue(Math.Max(0, balance), state.RateBp);
                state.Bonus += Rates.Accrue(Math.Max(0, balance), terms.BonusBp);
            }

            if (!day.IsMonthEnd) return;

            day.Post(EventKind.InterestEarned, account.Id, Interest(terms, state.Base, state.Bonus, balance, state.Opened!.Value),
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
