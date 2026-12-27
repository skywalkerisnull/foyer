using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting
{
    /// <summary>A credit card: paid in full from its statement, without interest, or a set payment each month with interest on the rest.</summary>
    public sealed record CardTerms(int RateBp, int StatementDay, int DueDay, bool PaidInFull, long SetPaymentCents, Guid PaidFrom) : AccountTerms
    {
        internal override IEnumerable<Guid> MovesMoneyWith => [PaidFrom];
    }
}

namespace Prospera.Forecasting.Behaviours
{
    internal sealed class CardBehaviour : IAccountBehaviour
    {
        public bool Handles(PlanAccount account) => account.Terms is CardTerms;

        public void StartOfDay(DayContext day, PlanAccount account)
        {
            var (terms, state) = ((CardTerms)account.Terms!, day.State<CardState>(account));
            if (state.Statement is not null) return;

            // The statement before the start isn't known. What is owed at the start stands in for it, and has accrued since then. A payment
            // that was already due comes off it today.
            var paid = day.Plan.Flows.Where(f => f.CaughtUp && (f.Kind == FlowKind.Transfer ? f.ToAccount : f.Kind == FlowKind.Income ? f.Account : null) == account.Id).Sum(f => f.AmountCents);
            state.Statement = Math.Max(0, Owed(day, account) - paid);
            if (terms.PaidInFull) return;
            var (rate, owed, charges) = (Math.Max(0, terms.RateBp), Owed(day, account), new List<long>());
            if (account.Known is not { } known)
            {
                state.Units = Rates.Accrue(owed, rate) * day.DaysSinceLast(terms.StatementDay);
                return;
            }

            var balance = day.Balance(account.Id);
            state.Units = Rates.Accrue(InterestCatchUp.Of(day.Date, known, terms.StatementDay, atClose: false, more => Math.Max(0, -balance - more), (_, nights, _) =>
            {
                charges.Add(Rates.Interest(Rates.Accrue(nights, rate)));
                return -charges[^1];
            }), rate);
            foreach (var cents in charges) day.Post(EventKind.InterestCharged, account.Id, -cents, SourceKind.Account, account.Id, account.ChangeId, account.Name);
        }

        public void CardStep(DayContext day, PlanAccount account)
        {
            var (terms, state) = ((CardTerms)account.Terms!, day.State<CardState>(account));
            if (!terms.PaidInFull && day.IsDayOfMonth(terms.StatementDay))
            {
                day.Post(EventKind.InterestCharged, account.Id, -Rates.Interest(state.Units), SourceKind.Account, account.Id, account.ChangeId, account.Name);
                state.Units = 0;
            }

            if (!day.IsDayOfMonth(terms.DueDay)) return;
            var pay = state.Paid = Math.Min(Owed(day, account), terms.PaidInFull ? state.Statement!.Value : Math.Max(0, terms.SetPaymentCents));
            // What was bought since an early payment is for the next statement.
            if (terms.PaidInFull ? account.Known?.Early?.Any(e => e.On == day.Date) == true : account.Known?.Settles(day.Date, pay) == true) return;
            day.Post(EventKind.TransferOut, terms.PaidFrom, -pay, SourceKind.Account, account.Id, account.ChangeId, account.Name);
            day.Post(EventKind.CardPayment, account.Id, pay, SourceKind.Account, account.Id, account.ChangeId, account.Name);
        }

        /// <summary>A set payment while anything is owed. Paid in full, each payment differs, so the last one goes until the next.</summary>
        public long RepaidWeekly(DayContext day, PlanAccount account)
        {
            var terms = (CardTerms)account.Terms!;
            return Rates.Weekly(12 * (terms.PaidInFull ? day.State<CardState>(account).Paid : Math.Min(Owed(day, account), Math.Max(0, terms.SetPaymentCents))));
        }

        public void Close(DayContext day, PlanAccount account)
        {
            var (terms, state) = ((CardTerms)account.Terms!, day.State<CardState>(account));
            if (day.IsDayOfMonth(terms.StatementDay)) state.Statement = Owed(day, account);
            if (!terms.PaidInFull) state.Units += Rates.Accrue(Owed(day, account), Math.Max(0, terms.RateBp));
        }

        private static long Owed(DayContext day, PlanAccount account) => Math.Max(0, -day.Balance(account.Id));

        private sealed class CardState
        {
            /// <summary>What was owed at the close of the last statement day.</summary>
            public long? Statement;
            public long Units;
            public long Paid;
        }
    }
}
