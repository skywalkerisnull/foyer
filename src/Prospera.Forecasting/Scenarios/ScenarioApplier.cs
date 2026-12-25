using System.Buffers.Binary;
using Prospera.Forecasting.Behaviours;

namespace Prospera.Forecasting;

/// <summary>
/// Turns a plan and a list of changes into the plan with them made. Each change works on what the one before left, and touches
/// nothing before its date. Assumptions hold for the whole run, so they are made last, wherever they are in the list. One that
/// can't be made is left out with the reason; it never stops the rest.
/// </summary>
public static class ScenarioApplier
{
    public static Applied Apply(Plan baseline, IReadOnlyList<Change> changes)
    {
        var (plan, leftOut) = (baseline, new List<LeftOut>());
        foreach (var change in changes.OrderBy(c => c is SetAssumption))
        {
            try
            {
                plan = Make(plan, change);
            }
            catch (CannotApplyException e)
            {
                leftOut.Add(new(change.Id, e.Message));
            }
            catch (Exception e) when (e is OverflowException or ArgumentOutOfRangeException)
            {
                leftOut.Add(new(change.Id, "Its amounts or dates are too large."));
            }
        }

        // What came before the start stays as the records have it.
        return new(ReferenceEquals(plan, baseline) ? plan : plan with { Records = baseline.Records ?? baseline }, leftOut);
    }

    private static Plan Make(Plan plan, Change change) => change switch
    {
        SetRate c => OnAccount(plan, c.Account, account => account.Terms switch
        {
            LoanTerms loan => WithRate(loan, c.From, c.RateBp, c.Id),
            SavingsTerms savings => savings with { BaseRates = RatesFrom(savings.BaseRates, c.From, c.RateBp, c.Id) },
            _ => throw new CannotApplyException("The account is not a loan or savings account with a rate."),
        }),
        ShiftRates c => plan with
        {
            Assumptions = plan.Assumptions with { RateShifts = [.. plan.Assumptions.RateShifts ?? [], new(c.From, c.Scope, c.DeltaBp, c.Id)] },
        },
        SetRepayment c => Repay(plan, c),
        SetRepaymentType c => Retyped(plan, c),
        Refinance c => Refinanced(plan, c),
        OneOff c => Once(plan, c),
        AddFlow c => Added(plan, c),
        ChangeFlow c => plan with { Flows = Changed(plan, c) },
        EndFlow c => plan with { Flows = Ended(plan, c) },
        ChangeSpending c => plan with { Spending = Changed(plan, c) },
        ChangePay c => plan with { Pays = Changed(plan, c) },
        AddPay c => Added(plan, c),
        BuyCar c => Bought(plan, c),
        BuyProperty c => Bought(plan, c),
        SetAssumption c => Assume(plan, c),
        _ => throw new CannotApplyException("This kind of change is not known."),
    };

    // Rates and loans.

    private static Plan OnAccount(Plan plan, Guid id, Func<PlanAccount, AccountTerms> change)
    {
        NeedAccount(plan, id);
        return plan with { Accounts = [.. plan.Accounts.Select(a => a.Id == id ? a with { Terms = change(a) } : a)] };
    }

    private static Plan OnLoan(Plan plan, Guid id, Func<LoanTerms, LoanTerms> change) =>
        OnAccount(plan, id, account => account.Terms is LoanTerms loan ? change(loan) : throw new CannotApplyException("The account is not a loan with terms."));

    private static LoanTerms WithRate(LoanTerms loan, DateOnly from, int rateBp, Guid change) => loan with
    {
        Rates = RatesFrom(loan.Rates, from, rateBp, change),
    };

    /// <summary>
    /// The rates with a new one from a date on. It is the rate that was asked for, whatever general shifts there are by that day
    /// and in whatever order the changes come; only shifts dated after it move it.
    /// </summary>
    private static IReadOnlyList<RateStep> RatesFrom(IReadOnlyList<RateStep> rates, DateOnly from, int rateBp, Guid change)
    {
        if (rateBp < 0) throw new CannotApplyException("The rate is below zero.");
        var before = rates.Where(r => r.From < from).ToList();

        // The earliest rate applies before its date too, so replacing it must leave it there.
        if (before.Count == 0 && from > DateOnly.MinValue) before.Add((rates.RateOn(from) ?? new(from, 0)) with { From = DateOnly.MinValue });
        return [.. before, new(from, rateBp, change, IsSet: true)];
    }

    private static LoanTerms WithChange(LoanTerms loan, DateOnly from, Guid change, Func<LoanChange, LoanChange> alter)
    {
        var changes = loan.Changes ?? [];
        var now = changes.InForce(from, c => c.From)
            ?? new(from, loan.Type, loan.InterestOnlyUntil, loan.TermEnds, loan.Repayments, loan.SetRepaymentCents);
        return loan with
        {
            Changes = [.. changes.Where(c => c.From < from), Alter(now.From == from ? now : now with { From = from, SetBy = SetBy.Before }), .. changes.Where(c => c.From > from).Select(Alter)],
        };

        LoanChange Alter(LoanChange terms) => alter(terms) with { ChangeId = change };
    }

    /// <summary>Paying only the interest ends a repayment that was set, until one is set from a later date.</summary>
    private static Plan Retyped(Plan plan, SetRepaymentType c)
    {
        var only = c.Type == RepaymentType.InterestOnly;
        if (only && c.InterestOnlyUntil is { } until) NotPast(plan, until);
        var ends = only;
        return OnLoan(plan, c.Loan, loan => WithChange(loan, c.From, c.Id, terms =>
        {
            terms = terms with { Type = c.Type, InterestOnlyUntil = only ? c.InterestOnlyUntil : null };
            if (terms.From > c.From && terms.SetBy != SetBy.Before) ends = false;
            return !ends ? terms : terms with { SetRepaymentCents = 0, SetBy = terms.From == c.From ? SetBy.InterestOnly : SetBy.Before };
        }));
    }

    private static Plan Repay(Plan plan, SetRepayment c)
    {
        NotNegative(c.SetRepaymentCents);
        if (c.Frequency == Frequency.Once) throw new CannotApplyException("A loan can't be repaid only once.");
        var holds = true;
        return OnLoan(plan, c.Loan, loan => WithChange(loan, c.From, c.Id, terms =>
        {
            // Until the loan is switched to interest only.
            if (terms.From > c.From && terms.SetBy == SetBy.InterestOnly) holds = false;
            return terms with
            {
                SetRepaymentCents = holds ? c.SetRepaymentCents : terms.SetRepaymentCents,
                SetBy = holds ? terms.From == c.From ? SetBy.Amount : SetBy.Before : terms.SetBy,
                Repayments = c.Frequency is { } frequency && frequency != terms.Repayments.Frequency
                    ? new(frequency, terms.Repayments.NextAfter(DayBefore(terms.From)) ?? terms.From, terms.Repayments.Last)
                    : terms.Repayments,
            };
        }));
    }

    private static Plan Refinanced(Plan plan, Refinance c)
    {
        NotNegative(c.CostsCents);
        NotPast(plan, c.On);
        if (c.TermEnds <= c.On) throw new CannotApplyException("The new term ends before it begins.");
        if (c.CostsCents > 0) NeedAccount(plan, c.CostsFrom);

        plan = OnLoan(plan, c.Loan, loan =>
        {
            if (loan.FixedUntil > c.On) loan = loan with { FixedUntil = c.On };
            return WithChange(WithRate(loan, c.On, c.RateBp, c.Id), c.On, c.Id, terms => terms with { TermEnds = c.TermEnds });
        });
        var name = plan.Accounts.First(a => a.Id == c.Loan).Name;
        return With(plan, flows: Paid(c.Id, "costs", $"{name}: refinancing", FlowKind.Bill, c.CostsFrom, null, c.CostsCents, c.On));
    }

    // Money in and out.

    private static Plan Once(Plan plan, OneOff c)
    {
        NotNegative(c.AmountCents);
        NotPast(plan, c.On);
        if (c.From is { } from) NeedAccount(plan, from);
        if (c.To is { } to) NeedAccount(plan, to);
        if (c.From == c.To) throw new CannotApplyException("It needs an account to come from or go to, and not the same one twice.");
        var kind = c.From is null ? FlowKind.Income : c.To is null ? FlowKind.Bill : FlowKind.Transfer;
        return With(plan, flows: Paid(c.Id, "one-off", c.Name, kind, (c.From ?? c.To)!.Value, kind == FlowKind.Transfer ? c.To : null, c.AmountCents, c.On));
    }

    private static Plan Added(Plan plan, AddFlow c)
    {
        NotNegative(c.Flow.AmountCents);
        NeedAccount(plan, c.Flow.Account);
        if (c.Flow.Kind == FlowKind.Transfer) NeedAccount(plan, c.Flow.ToAccount);
        if (c.Flow.Tax is FlowTax.RentalIncome or FlowTax.RentalCost && plan.Rentals.All(r => r.Id != c.Flow.RentalId))
            throw new CannotApplyException("The rental it is for is not in the plan.");
        NotPast(plan, c.Flow.Schedule);
        return With(plan, flows: [c.Flow with { ChangeId = c.Id, AmountAsAt = c.Flow.AmountAsAt ?? AsAt(plan, c.Flow.Schedule) }]);
    }

    private static Plan Added(Plan plan, AddPay c)
    {
        NotNegative(c.Pay.GrossYearlyCents, c.Pay.SacrificePerPayCents, c.Pay.NetPerPayCents ?? 0, c.Pay.PercentOfPayBp);
        NeedAccount(plan, c.Pay.Account);
        if (c.Pay.SuperAccount is { } super) NeedAccount(plan, super);
        if (plan.People.All(p => p.Id != c.Pay.PersonId)) throw new CannotApplyException("The person it is paid to is not in the plan.");
        if (plan.Pays.Any(p => p.Id == c.Pay.Id)) throw AlreadyMade();
        NotPast(plan, c.Pay.Schedule);
        return plan with { Pays = [.. plan.Pays, c.Pay with { ChangeId = c.Id, AmountAsAt = c.Pay.AmountAsAt ?? AsAt(plan, c.Pay.Schedule) }] };
    }

    private static IReadOnlyList<Flow> Changed(Plan plan, ChangeFlow c)
    {
        OneOf(c.AmountCents, c.PercentBp);
        return Split(plan.Flows, f => f.Id == c.Flow, f => f.Schedule, (f, schedule) => f with { Schedule = schedule }, c.From, null, flow => flow with
        {
            AmountCents = c.AmountCents ?? Rates.Portion(flow.AmountCents, c.PercentBp!.Value, 10_000),
            AmountAsAt = c.AmountCents is null ? flow.AmountAsAt : c.From,
            ChangeId = c.Id,
        });
    }

    private static IReadOnlyList<Flow> Ended(Plan plan, EndFlow c) =>
        Split(plan.Flows, f => f.Id == c.Flow, f => f.Schedule, (f, schedule) => f with { Schedule = schedule }, c.On, null, _ => null);

    private static IReadOnlyList<Pay> Changed(Plan plan, ChangePay c)
    {
        NotNegative(c.GrossYearlyCents ?? 0, c.PercentOfPayBp ?? 0);
        if (c.GrossYearlyCents is null && c.PercentOfPayBp is null) throw new CannotApplyException("It needs a new salary or a percentage.");
        NotBackwards(c.From, c.To);
        if (c.To is { } to) NotPast(plan, to);
        return Split(plan.Pays, p => p.Id == c.Pay, p => p.Schedule, (p, schedule) => p with { Schedule = schedule }, c.From, c.To, pay =>
        {
            pay = pay with { PercentOfPayBp = checked((int)Rates.Portion(pay.PercentOfPayBp, c.PercentOfPayBp ?? 10_000, 10_000)), ChangeId = c.Id };
            return c.GrossYearlyCents is { } gross ? pay with { GrossYearlyCents = gross, NetPerPayCents = null, AmountAsAt = c.From } : pay;
        });
    }

    private static IReadOnlyList<SpendingLine> Changed(Plan plan, ChangeSpending c)
    {
        OneOf(c.WeeklyCents, c.PercentBp);
        if (c.Spending is null && c.WeeklyCents is not null) throw new CannotApplyException("A weekly amount needs one kind of spending.");
        NotBackwards(c.From, c.To);
        if (c.To is { } ends) NotPast(plan, ends);

        var (lines, found) = (new List<SpendingLine>(), false);
        foreach (var line in plan.Spending)
        {
            var (first, last) = (Later(line.From, c.From), Earlier(line.To, c.To));
            // What goes into an account isn't spent, so a change to all spending leaves it.
            if ((c.Spending is { } id ? line.Id != id : line.ToAccount is not null) || last < first)
            {
                lines.Add(line);
                continue;
            }

            found = true;
            if (!(line.From >= c.From)) lines.Add(line with { To = DayBefore(c.From) });
            lines.Add(line with
            {
                From = first,
                To = last,
                WeeklyCents = c.WeeklyCents ?? (line.Set is null ? Rates.Portion(line.WeeklyCents, c.PercentBp!.Value, 10_000) : line.WeeklyCents),
                // The run takes its bills and repayments off, as every change leaves them.
                Set = c.WeeklyCents is { } whole ? new(whole, c.From, line.Kept?.ShareBp ?? 10_000) : line.Set is { } set ? set with { ShareBp = PartOf(set.ShareBp, c) } : null,
                AmountAsAt = c.WeeklyCents is null ? line.AmountAsAt : c.From,
                // An amount given is the whole of it, bills and repayments included. A percentage is of what they leave.
                Repays = line.Repays is { } repays ? repays with { ShareBp = c.WeeklyCents is null ? PartOf(repays.ShareBp, c) : line.Kept?.ShareBp ?? 10_000 } : null,
                ChangeId = c.Id,
            });
            if (c.To is { } to && !(line.To <= to)) lines.Add(line with { From = to.AddDays(1) });
        }

        return found ? lines : throw NotThere();

        static int PartOf(int shareBp, ChangeSpending c) => checked((int)Rates.Portion(shareBp, c.PercentBp!.Value, 10_000));
    }

    /// <summary>
    /// Changes the part of something repeated that falls in a period, and leaves the rest, which keeps its id. A null in place of
    /// the part ends it.
    /// </summary>
    private static List<T> Split<T>(IReadOnlyList<T> all, Func<T, bool> isIt, Func<T, Schedule> scheduleOf, Func<T, Schedule, T> withSchedule,
        DateOnly from, DateOnly? to, Func<T, T?> change) where T : class
    {
        NotBackwards(from, to);
        var (parts, found) = (new List<T>(), false);
        foreach (var one in all)
        {
            var schedule = scheduleOf(one);
            // What was already owed at the start isn't a scenario's to change.
            if (!isIt(one) || one is Flow { CaughtUp: true } || schedule.CountBetween(from, to ?? DateOnly.MaxValue) == 0)
            {
                parts.Add(one);
                continue;
            }

            found = true;
            if (from > DateOnly.MinValue && schedule.CountBetween(DateOnly.MinValue, DayBefore(from)) > 0)
                parts.Add(withSchedule(one, schedule with { Last = DayBefore(from) }));
            if (change(one) is { } changed)
                parts.Add(withSchedule(changed, schedule with { Starting = Later(schedule.Starting, from), Last = Earlier(schedule.Last, to) }));
            if (to is { } end && schedule.NextAfter(end) is not null)
                parts.Add(withSchedule(one, schedule with { Starting = end.AddDays(1) }));
        }

        return found ? parts : throw NotThere();
    }

    // Purchases. An account opens empty, and dated transfers fill it: what is borrowed comes out of the loan.

    private static Plan Bought(Plan plan, BuyCar c)
    {
        NotNegative(c.PriceCents, c.DepositCents, c.RateBp, c.DepreciationBp);
        if (c.Months < 1) throw new CannotApplyException("The loan needs a term.");
        if (c.Frequency == Frequency.Once) throw new CannotApplyException("A loan can't be repaid only once.");

        // The rate of a car loan is taken to be fixed, so general shifts pass it by.
        return Bought(plan, c.Id, c.On, c.Name, AccountType.Vehicle, c.PriceCents, c.DepositCents, c.DepositFrom, c.PaidFrom, c.Owners, -c.DepreciationBp,
            new([new(c.On, c.RateBp, c.Id)], RepaymentType.PrincipalAndInterest, null, c.On.AddMonths(c.Months), new(c.Frequency, c.On, Starting: c.On.AddDays(1)),
                0, c.PaidFrom, [], c.On.Day, FixedUntil: DateOnly.MaxValue));
    }

    private static Plan Bought(Plan plan, BuyProperty c)
    {
        NotNegative(c.PriceCents, c.DepositCents, c.CostsCents, c.RateBp, c.WeeklyRentCents, c.YearlyCostsCents, c.CapitalWorksYearlyCents);
        if (c.Years < 1) throw new CannotApplyException("The loan needs a term.");
        if (c.CostsCents > 0) NeedAccount(plan, c.DepositFrom);
        var (rent, costs) = (c.Investment && c.WeeklyRentCents > 0, c.YearlyCostsCents > 0);
        if (rent || costs) NeedAccount(plan, c.PaidFrom);

        var until = c.Type == RepaymentType.InterestOnly && c.InterestOnlyYears > 0 ? c.On.AddYears(c.InterestOnlyYears) : (DateOnly?)null;
        plan = Bought(plan, c.Id, c.On, c.Name, AccountType.Property, c.PriceCents, c.DepositCents, c.DepositFrom, c.PaidFrom, c.Owners, c.GrowthBp,
            new(RatesFrom([], c.On, c.RateBp, c.Id), c.Type, until, c.On.AddYears(c.Years),
                new(Frequency.Monthly, c.On, Starting: c.On.AddDays(1)), 0, c.PaidFrom, [], c.On.Day));

        var flows = new List<Flow>(Paid(c.Id, "costs", $"{c.Name}: costs of buying", FlowKind.Bill, c.DepositFrom, null, c.CostsCents, c.On));
        Guid? rental = c.Investment ? Part(c.Id, "rental") : null;
        if (rent)
        {
            // The first week's rent comes at its end.
            flows.Add(new(Part(c.Id, "rent"), $"{c.Name}: rent", FlowKind.Income, c.PaidFrom, null, c.WeeklyRentCents,
                new(Frequency.Weekly, c.On.AddDays(7)), Indexation.Inflation, 0, FlowTax.RentalIncome, rental, c.Id, c.On));
        }

        if (costs)
        {
            flows.Add(new(Part(c.Id, "running costs"), $"{c.Name}: running costs", FlowKind.Bill, c.PaidFrom, null, Rates.Portion(c.YearlyCostsCents, 1, 12),
                new(Frequency.Monthly, c.On, Starting: c.On.AddDays(1)), Indexation.Inflation, 0, c.Investment ? FlowTax.RentalCost : FlowTax.None, rental, c.Id, c.On));
        }

        if (rental is { } id)
        {
            Guid? loan = c.PriceCents > c.DepositCents ? Part(c.Id, "loan") : null;
            plan = plan with { Rentals = [.. plan.Rentals, new(id, Part(c.Id, "bought"), loan, c.CapitalWorksYearlyCents, c.NewBuild, c.On)] };
        }

        return With(plan, flows: flows);
    }

    private static Plan Bought(Plan plan, Guid change, DateOnly on, string name, AccountType type, long price, long deposit, Guid depositFrom, Guid paidFrom,
        IReadOnlyList<Owner> owners, int growthBp, LoanTerms loan)
    {
        NotPast(plan, on);
        if (deposit > price) throw new CannotApplyException("The deposit is more than the price.");
        if (deposit > 0) NeedAccount(plan, depositFrom);
        if (deposit < price) NeedAccount(plan, paidFrom);

        var (bought, borrowed) = (Part(change, "bought"), Part(change, "loan"));
        var accounts = new List<PlanAccount> { new(bought, name, type, 0, owners, new GrowthTerms(growthBp), change) };
        if (deposit < price) accounts.Add(new(borrowed, $"{name} loan", AccountType.Loan, 0, owners, loan, change));
        return With(plan, accounts,
        [
            .. Paid(change, "deposit", $"{name}: deposit", FlowKind.Transfer, depositFrom, bought, deposit, on),
            .. Paid(change, "borrowed", $"{name}: borrowed", FlowKind.Transfer, borrowed, bought, price - deposit, on),
        ]);
    }

    private static Plan Assume(Plan plan, SetAssumption c)
    {
        AccountType type;
        switch (c.Key)
        {
            case AssumptionKey.Inflation: return plan with { Assumptions = plan.Assumptions with { InflationBp = c.ValueBp } };
            case AssumptionKey.WageGrowth: return plan with { Assumptions = plan.Assumptions with { WageGrowthBp = c.ValueBp } };
            case AssumptionKey.PropertyGrowth: type = AccountType.Property; break;
            case AssumptionKey.SharesGrowth: type = AccountType.Shares; break;
            case AssumptionKey.SuperGrowth: type = AccountType.Super; break;
            case AssumptionKey.VehicleGrowth: type = AccountType.Vehicle; break;
            default: throw new CannotApplyException("This assumption is not known.");
        }

        return plan with
        {
            Accounts = [.. plan.Accounts.Select(a => a.Type == type && a.Terms is GrowthTerms growth
                ? a with { Terms = growth with { YearlyRateBp = c.ValueBp }, ChangeId = BoughtBy(a) ?? c.Id } : a)],
        };

        // What was bought still comes from its purchase.
        static Guid? BoughtBy(PlanAccount account) => account.ChangeId is { } by && account.Id == Part(by, "bought") ? by : null;
    }

    // Helpers.

    private static Plan With(Plan plan, IReadOnlyList<PlanAccount>? accounts = null, IReadOnlyList<Flow>? flows = null)
    {
        if ((accounts ?? []).Any(a => plan.Accounts.Any(p => p.Id == a.Id)) || (flows ?? []).Any(f => plan.Flows.Any(p => p.Id == f.Id))) throw AlreadyMade();
        return plan with { Accounts = [.. plan.Accounts, .. accounts ?? []], Flows = [.. plan.Flows, .. flows ?? []] };
    }

    /// <summary>Something paid once, or nothing when there is nothing to pay.</summary>
    private static Flow[] Paid(Guid change, string part, string name, FlowKind kind, Guid account, Guid? to, long cents, DateOnly on) =>
        cents == 0 ? [] : [new(Part(change, part), name, kind, account, to, cents, new(Frequency.Once, on), ChangeId: change, AmountAsAt: on)];

    /// <summary>Everything a change can add besides what has its own id. Later changes can name any of them.</summary>
    public static readonly IReadOnlyList<string> Parts = ["bought", "loan", "deposit", "borrowed", "costs", "rental", "rent", "running costs", "one-off"];

    /// <summary>
    /// The id of one of the <see cref="Parts"/> a change adds, always the same for the same change and part. A purchase adds the
    /// accounts "bought" and "loan".
    /// </summary>
    public static Guid Part(Guid change, string part)
    {
        if (!Parts.Contains(part)) throw new ArgumentException($"'{part}' is not one of the parts.", nameof(part));

        // FNV-1a, over the change's id and then the part's name, for each half.
        Span<byte> bytes = stackalloc byte[16];
        change.TryWriteBytes(bytes);
        var (first, second) = (14695981039346656037UL, 14695981039346656037UL ^ 0xFF);
        foreach (var b in bytes) Mix(b);
        foreach (var letter in part) Mix((byte)letter);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, first);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..], second);
        return new(bytes);

        void Mix(byte b)
        {
            first = unchecked((first ^ b) * 1099511628211UL);
            second = unchecked((second ^ b) * 1099511628211UL);
        }
    }

    /// <summary>What an amount without a date is as at: the first time it is due in the run.</summary>
    private static DateOnly AsAt(Plan plan, Schedule schedule) => schedule.First > plan.Start ? schedule.First : plan.Start;

    private static DateOnly DayBefore(DateOnly date) => date > DateOnly.MinValue ? date.AddDays(-1) : date;

    private static DateOnly Later(DateOnly? one, DateOnly other) => one > other ? one.Value : other;

    private static DateOnly? Earlier(DateOnly? one, DateOnly? other) => one is null || other < one ? other : one;

    private static void NeedAccount(Plan plan, Guid? id)
    {
        if (plan.Accounts.All(a => a.Id != id)) throw new CannotApplyException("The account is not in the plan.");
    }

    private static void NotNegative(params ReadOnlySpan<long> amounts)
    {
        foreach (var amount in amounts)
        {
            if (amount < 0) throw new CannotApplyException("An amount is below zero.");
        }
    }

    private static void OneOf(long? cents, int? percentBp)
    {
        if (cents is null == percentBp is null) throw new CannotApplyException("It needs either an amount or a percentage.");
        NotNegative(cents ?? percentBp!.Value);
    }

    private static void NotBackwards(DateOnly from, DateOnly? to)
    {
        if (to < from) throw new CannotApplyException("It ends before it begins.");
    }

    private static void NotPast(Plan plan, DateOnly on)
    {
        if (on < plan.Start) throw new CannotApplyException("Its date is before the forecast begins.");
    }

    /// <summary>For something added: one with dates from the start on counts from there.</summary>
    private static void NotPast(Plan plan, Schedule schedule)
    {
        if (schedule.First < plan.Start && schedule.NextAfter(DayBefore(plan.Start)) is null) NotPast(plan, schedule.First);
    }

    private static CannotApplyException NotThere() => new("What it changes is not in the plan, or has ended by then.");

    private static CannotApplyException AlreadyMade() => new("It has already been made.");

    private sealed class CannotApplyException(string reason) : Exception(reason);
}
