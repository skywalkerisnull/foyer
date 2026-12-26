using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting
{
    /// <summary>Days in a row, by their nights: the balance at each day's close. Null is without a beginning, or an end.</summary>
    /// <param name="From">The first night.</param>
    /// <param name="To">The last night.</param>
    public sealed record DaySpan(DateOnly? From, DateOnly? To)
    {
        public static readonly DaySpan Always = new(null, null);

        public bool Has(DateOnly night) => !(night < From) && !(night > To);

        public bool Overlaps(DaySpan other) => !(To < other.From) && !(other.To < From);
    }

    /// <summary>A yearly rate from a date on. The earliest one of a list applies before its date too.</summary>
    /// <param name="IsSet">
    /// Whether it is exactly this rate on its date, as a what-if sets it: only general shifts dated after it move it. Otherwise
    /// every shift in force is added to it.
    /// </param>
    public sealed record RateStep(DateOnly From, int RateBp, Guid? ChangeId = null, bool IsSet = false);

    public enum RepaymentType { PrincipalAndInterest, InterestOnly }

    /// <param name="InterestOnlyUntil">The last day of interest only; repayments of principal begin after it.</param>
    /// <param name="SetRepaymentCents">What the household pays each time, when that is more than the minimum.</param>
    /// <param name="FixedUntil">Until this day, general rate shifts pass the loan by. Null for a variable loan.</param>
    /// <param name="Changes">Terms that replace these from a date, in order; for one date the last wins.</param>
    /// <param name="OffsetDays">When each of the offsets is one. One that isn't here always is.</param>
    public sealed record LoanTerms(IReadOnlyList<RateStep> Rates, RepaymentType Type, DateOnly? InterestOnlyUntil, DateOnly TermEnds,
        Schedule Repayments, long SetRepaymentCents, Guid PaidFrom, IReadOnlyList<Guid> Offsets, int ChargeDay = 1,
        DateOnly? FixedUntil = null, IReadOnlyList<LoanChange>? Changes = null, IReadOnlyList<OffsetDays>? OffsetDays = null) : AccountTerms
    {
        internal override IEnumerable<Guid> MovesMoneyWith => [PaidFrom];

        internal IEnumerable<DaySpan> DaysOf(Guid offset) => OffsetDays?.Where(o => o.Account == offset).Select(o => o.Days).DefaultIfEmpty(DaySpan.Always) ?? [DaySpan.Always];
    }

    /// <summary>A time that an offset account is a loan's.</summary>
    public sealed record OffsetDays(Guid Account, DaySpan Days);

    /// <summary>How a loan is repaid from a date on, in place of what its terms said.</summary>
    public sealed record LoanChange(DateOnly From, RepaymentType Type, DateOnly? InterestOnlyUntil, DateOnly TermEnds, Schedule Repayments,
        long SetRepaymentCents, Guid? ChangeId = null, SetBy SetBy = SetBy.Before);

    /// <summary>Where a change's set repayment comes from: what was in force before it, an amount given, or a switch to interest only, which ends it.</summary>
    public enum SetBy { Before, Amount, InterestOnly }
}

namespace Prospera.Forecasting.Behaviours
{
    /// <summary>
    /// A loan. Interest accrues daily on what is owed less what its offset accounts hold, is added on the charge day, and each
    /// repayment is the greater of the minimum and the set one.
    /// </summary>
    internal sealed class LoanBehaviour : IAccountBehaviour
    {
        public bool Handles(PlanAccount account) => account.Terms is LoanTerms;

        public void StartOfDay(DayContext day, PlanAccount account)
        {
            var (terms, state) = ((LoanTerms)account.Terms!, day.State<LoanState>(account));

            var before = state.Repaying;
            state.Repaying = terms.Changes.InForce(day.Date, c => c.From)
                ?? new(DateOnly.MinValue, terms.Type, terms.InterestOnlyUntil, terms.TermEnds, terms.Repayments, terms.SetRepaymentCents);
            if (before is null || (before.Type, before.TermEnds, before.Repayments) != (state.Repaying.Type, state.Repaying.TermEnds, state.Repaying.Repayments))
            {
                // Including today, whose repayment is the first under these terms.
                state.WorkOutBefore = true;
                state.NextDue = state.Repaying.Repayments.NextAfter(DateOnly.FromDayNumber(Math.Max(0, day.Date.DayNumber - 1)));
            }

            var (rate, step, shift) = RateOn(day.Plan, terms, day.Date);
            if (before is not null && rate != state.RateBp) state.WorkOutAfter = true;
            state.RateBp = rate;

            if (before is null)
            {
                // What accrued before the start is still to be charged, and what was charged since the last repayment still to be repaid.
                CatchUp(day, day.Recorded(account), state);
            }

            // The latest change in force is what the loan's events are put down to.
            state.ChangeId = account.ChangeId;
            var since = DateOnly.MinValue;
            Mark(shift.From, shift.ChangeId);
            Mark(step?.From, step?.ChangeId);
            Mark(state.Repaying.From, state.Repaying.ChangeId);

            void Mark(DateOnly? from, Guid? change)
            {
                if (change is not null && from >= since) (state.ChangeId, since) = (change, from.Value);
            }
        }

        /// <summary>The interest from before the start, by the terms that were recorded, whatever a scenario changes from then on.</summary>
        private static void CatchUp(DayContext day, PlanAccount recorded, LoanState state)
        {
            var terms = (LoanTerms)recorded.Terms!;
            var rate = RateOn(day.Records, terms, day.Date).RateBp;
            state.ChargedSinceRepayment = ChargedAndNotRepaid(day, recorded);
            if (recorded.Known is not { } known)
            {
                state.Units = Rates.Accrue(AccruesOn(day, recorded), rate) * day.DaysSinceLast(terms.ChargeDay);
                return;
            }

            var charges = new List<long>();
            var repaid = RepaidBefore(day.Records, terms);
            var nights = InterestCatchUp.Of(day.Date, known, terms.ChargeDay, atClose: false, more => AccruesOn(day, recorded, -more), (on, owed, _) =>
            {
                var cents = Rates.Interest(Rates.Accrue(owed, RateOn(day.Records, terms, on).RateBp));
                if (on > repaid) state.ChargedSinceRepayment += cents;
                charges.Add(cents);
                return -cents;
            });
            state.Units = Rates.Accrue(nights, rate);
            // Only now, because the nights go by the opening balance.
            foreach (var cents in charges) day.Post(EventKind.InterestCharged, recorded.Id, -cents, SourceKind.Account, recorded.Id, recorded.ChangeId, recorded.Name);
        }

        public void LoanStep(DayContext day, PlanAccount account)
        {
            var (terms, state) = ((LoanTerms)account.Terms!, day.State<LoanState>(account));
            var repaying = state.Repaying!;

            // Money drawn since yesterday, which is also how a loan taken out during the run begins.
            if (Owed(day, account) > state.OwedAfter) state.WorkOutBefore = true;
            if (state.WorkOutBefore) WorkOut(day, account, state, day.Date);
            state.WorkOutBefore = false;
            state.Weekly = Weekly(day, account, state);

            if (day.IsDayOfMonth(terms.ChargeDay)) Charge(day, account, state);
            if (state.NextDue == day.Date)
            {
                state.NextDue = repaying.Repayments.NextAfter(day.Date);
                Repay(day, account, terms.PaidFrom, state);
            }

            var interestOnlyEnds = repaying.Type == RepaymentType.InterestOnly && repaying.InterestOnlyUntil == day.Date && day.Date < repaying.TermEnds;
            if ((state.WorkOutAfter || interestOnlyEnds) && day.Date < DateOnly.MaxValue)
            {
                var old = state.LastRepayment;
                WorkOut(day, account, state, day.Date.AddDays(1));
                if (interestOnlyEnds && state.Minimum is { } minimum && Owed(day, account) > 0)
                {
                    var now = Math.Max(minimum, repaying.SetRepaymentCents);
                    day.Warn(WarningKind.InterestOnlyEnded, day.Date, account.Id, now,
                        $"{account.Name}: repayments go from {Dollars.Text(old)} to {Dollars.Text(now)}");
                }
            }

            state.WorkOutAfter = false;
            state.OwedAfter = Owed(day, account);

            if (day.Date < repaying.TermEnds) state.WarnedNotCleared = false;
            else if (state.OwedAfter > 0 && !state.WarnedNotCleared)
            {
                day.Warn(WarningKind.LoanNotCleared, day.Date, account.Id, state.OwedAfter, account.Name);
                state.WarnedNotCleared = true;
            }
        }

        /// <summary>What is owed, with the interest waiting to be charged when the payment covers that too: it is charged first, so nothing is left.</summary>
        public long Takes(DayContext day, PlanAccount account, long cents)
        {
            var (owed, state) = (Owed(day, account), day.State<LoanState>(account));
            if (owed == 0 || cents < owed + Rates.Interest(state.Units)) return Math.Min(cents, owed);
            Charge(day, account, state);
            return Owed(day, account);
        }

        public long RepaidWeekly(DayContext day, PlanAccount account) => day.State<LoanState>(account).Weekly;

        /// <summary>The repayment in force, or a year's interest at today's debt and rate when that is all that is repaid, spread over the weeks. Interest that waits for the next repayment is no part of that debt.</summary>
        private static long Weekly(DayContext day, PlanAccount account, LoanState state)
        {
            if (Owed(day, account) == 0) return 0;
            var perYear = state.Repaying!.Repayments.PerYear;
            var yearly = state.Minimum * perYear ?? Rates.Interest(Rates.Accrue(Math.Max(0, AccruesOn(day, account) - state.ChargedSinceRepayment), state.RateBp) * 365);
            return Rates.Weekly(Math.Max(yearly, state.Repaying.SetRepaymentCents * perYear));
        }

        public void Close(DayContext day, PlanAccount account)
        {
            var state = day.State<LoanState>(account);
            state.Units += Rates.Accrue(AccruesOn(day, account), state.RateBp);
        }

        /// <summary>What a loan is charged interest on: what is owed less what its offset accounts hold.</summary>
        /// <param name="more">What more was owed at the time, or less.</param>
        internal static long AccruesOn(DayContext day, PlanAccount account, long more = 0)
        {
            var owed = Math.Max(0, more - day.Balance(account.Id));
            if (owed == 0) return 0;
            var terms = (LoanTerms)account.Terms!;
            foreach (var offset in terms.Offsets)
            {
                if (terms.OffsetDays is not null && !terms.DaysOf(offset).Any(d => d.Has(day.Date))) continue;
                // One that has been closed holds nothing.
                if (day.Has(offset)) owed -= Math.Max(0, day.Balance(offset));
            }

            return Math.Max(0, owed);
        }

        /// <summary>
        /// The interest charged since the last repayment before the start. It is taken to be in the opening balance, so it is
        /// worked out from it: of a balance that is a debt and its interest for some days, the part that is the interest. What was
        /// repaid before the start is taken to follow the same schedule. A repayment due on the start is the run's to make.
        /// </summary>
        internal static long ChargedAndNotRepaid(DayContext day, PlanAccount account)
        {
            var (terms, start) = ((LoanTerms)account.Terms!, day.Plan.Start);
            if (RepaidBefore(day.Records, terms) is not { } repaid) return 0;

            // What the balance doesn't have yet is charged by the run.
            var through = account.Known is { } known && known.Through < start ? known.Through : start;
            var days = DayContext.LastOnOrBefore(through, terms.ChargeDay).DayNumber - DayContext.LastOnOrBefore(repaid, terms.ChargeDay).DayNumber;
            if (days <= 0) return 0;
            var units = (long)RateOn(day.Records, terms, start).RateBp * days;
            return Rates.Portion(AccruesOn(day, account), units, Rates.UnitsPerCent + units);
        }

        /// <summary>The last date before the start that a repayment was due on. What was charged up to then is taken to be repaid, or paid late on the first day.</summary>
        private static DateOnly? RepaidBefore(Plan plan, LoanTerms terms)
        {
            var before = DateOnly.FromDayNumber(Math.Max(0, plan.Start.DayNumber - 1));
            var dueToday = RepaidBy(plan.Start).CountBetween(plan.Start, plan.Start) > 0;
            return RepaidBy(before).LastBy(dueToday ? before : plan.Start);

            Schedule RepaidBy(DateOnly date) => terms.Changes.InForce(date, c => c.From)?.Repayments ?? terms.Repayments;
        }

        /// <summary>A loan's rate on a date, with the step and the general shift that make it.</summary>
        internal static (int RateBp, RateStep? Step, Shifted Shift) RateOn(Plan plan, LoanTerms terms, DateOnly date)
        {
            var step = terms.Rates.RateOn(date);
            var shift = terms.FixedUntil > date ? default : plan.Assumptions.RateShifts.ShiftOn(date, RateScope.VariableLoans, step);
            return (Math.Max(0, (step?.RateBp ?? 0) + shift.DeltaBp), step, shift);
        }

        private static long Owed(DayContext day, PlanAccount account) => Math.Max(0, -day.Balance(account.Id));

        /// <summary>
        /// Works the minimum out over the repayments left from a day on. There is none while the loan is interest only, nor when no
        /// repayment is left in its term: then each repayment is the interest charged since the last.
        /// </summary>
        private static void WorkOut(DayContext day, PlanAccount account, LoanState state, DateOnly from)
        {
            var repaying = state.Repaying!;
            if (repaying.Type == RepaymentType.InterestOnly && !(repaying.InterestOnlyUntil < from))
            {
                state.Minimum = null;
                return;
            }

            var left = repaying.Repayments.CountBetween(from, repaying.TermEnds);
            if (left > 0) state.Minimum = Rates.Repayment(Owed(day, account), state.RateBp, repaying.Repayments.PerYear, left);
        }

        private static void Charge(DayContext day, PlanAccount account, LoanState state)
        {
            var interest = Rates.Interest(state.Units);
            state.Units = 0;
            state.ChargedSinceRepayment += interest;
            day.Post(EventKind.InterestCharged, account.Id, -interest, SourceKind.Account, account.Id, state.ChangeId, account.Name);
        }

        private static void Repay(DayContext day, PlanAccount account, Guid paidFrom, LoanState state)
        {
            var repaying = state.Repaying!;
            var owed = Owed(day, account);
            if (owed > 0)
            {
                var all = owed + Rates.Interest(state.Units);
                var pay = Math.Max(state.Minimum ?? state.ChargedSinceRepayment, repaying.SetRepaymentCents);
                if (account.Known?.Settles(day.Date, pay) == true)
                {
                    state.ChargedSinceRepayment = 0;
                    return;
                }

                // The last of the term takes the little that is left: the minimum spreads a year evenly, and interest is by the day.
                if (state.Minimum is not null && day.Date <= repaying.TermEnds && !(state.NextDue <= repaying.TermEnds)) pay = all;

                if (pay >= all)
                {
                    Charge(day, account, state);
                    pay = all;
                }

                pay = Math.Min(pay, Owed(day, account));
                day.Post(EventKind.TransferOut, paidFrom, -pay, SourceKind.Account, account.Id, state.ChangeId, account.Name);
                day.Post(EventKind.Repayment, account.Id, pay, SourceKind.Account, account.Id, state.ChangeId, account.Name);
                state.LastRepayment = pay;
            }

            state.ChargedSinceRepayment = 0;
        }

        private sealed class LoanState
        {
            /// <summary>How the loan is being repaid today.</summary>
            public LoanChange? Repaying;
            public DateOnly? NextDue;
            public int RateBp;
            public Guid? ChangeId;

            /// <summary>Interest since the last charge.</summary>
            public long Units;
            public long ChargedSinceRepayment;

            /// <summary>The minimum repayment, or null while each repayment is the interest charged.</summary>
            public long? Minimum;
            public long LastRepayment;
            public long OwedAfter;
            /// <summary>What it is being repaid a week.</summary>
            public long Weekly;
            public bool WorkOutBefore;
            public bool WorkOutAfter;
            public bool WarnedNotCleared;
        }
    }
}
