using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using static Prospera.IntegrationTests.Household;
using Frequency = Prospera.Contracts.V1.Frequency;
using RepaymentType = Prospera.Contracts.V1.RepaymentType;

namespace Prospera.IntegrationTests;

/// <summary>
/// The join between what the records show and the forecast's first day: whatever each account's file has got to, every payment is
/// counted once, and so is a loan's interest. The one exception is what is named as left out.
/// </summary>
public class RecordsJoinTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly DateOnly Start = new(2026, 12, 28);
    private static readonly DateOnly End = new(2027, 1, 31);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum What { Bill, Pay, Transfer, Savings, Card, CardCarried, Loan, InterestOnly, LoanWithoutTerms }

    /// <summary>How far an account's file goes: to the start, to well before the payment, or to the start but without the payment.</summary>
    public enum File { Current, Old, WithoutIt }

    /// <param name="InterestDay">Whether the forecast starts on the day the other account's interest is charged or paid.</param>
    private sealed record Case(What What, DateOnly Due, DateOnly? Paid, File Own, File Other, bool InterestDay = false)
    {
        /// <summary>Savings pay interest on the month's last day, so to start on theirs is to start on another day.</summary>
        public DateOnly Start => What == What.Savings && InterestDay ? new(2026, 12, 31) : RecordsJoinTests.Start;

        /// <summary>A day of December for a start on the 28th.</summary>
        public DateOnly At(int day) => Start.AddDays(day - 28);

        public int ChargeDay => InterestDay ? 28 : 15;
        public int RateBp => What switch { What.Savings => 400, What.CardCarried => 2_000, What.Loan or What.InterestOnly => 600, _ => 0 };

        public override string ToString() => $"{What} due {Due:dd MMM}, paid {(Paid is { } p ? p.ToString("dd MMM") : "never")}, own file {Own}, other file {Other}";
    }

    private const long Everyday = 1_000_000;
    private static readonly DateOnly LoanOldEnds = new(2026, 11, 16);

    private static bool HasOther(What what) => what is not (What.Bill or What.Pay);
    private static long AmountOf(What what) => what switch
    {
        What.Bill => 215_000, What.Pay => 250_000, What.Transfer or What.Savings => 230_000, What.CardCarried => 100_000, What.Card => 300_000, What.Loan => 390_000, What.InterestOnly => 295_890, _ => 60_000,
    };

    /// <summary>What the other account begins with, before a fee of $1.00.</summary>
    private static long OpeningOf(What what) => what switch { What.Transfer or What.Savings => 500_100, What.CardCarried => -599_900, What.Card => -299_900, What.LoanWithoutTerms => -1_999_900, _ => -59_999_900 };

    private static IEnumerable<Case> Cases(What what, bool interestDay)
    {
        var early = what is What.Loan or What.InterestOnly ? 6 : 3;
        foreach (var (due, paid) in new (int Due, int? Paid)[] { (20, 20 - early), (20, 20), (20, 23), (22, 28), (20, null), (28, 28 - early), (28, 28), (28, null), (30, 30 - early), (30, 28), (30, null), (10, null) })
        {
            foreach (var own in new[] { File.Current, File.Old })
            {
                foreach (var other in HasOther(what) ? new[] { File.Current, File.Old, File.WithoutIt } : [File.Current])
                {
                    // Something has to show a payment that was made for it to be known that it was late, early or today; one nobody shows is taken to be on time.
                    if (other == File.WithoutIt && (paid is null || own == File.Old)) continue;
                    var one = new Case(what, default, null, own, other, interestDay);
                    yield return one with { Due = one.At(due), Paid = paid is { } day ? one.At(day) : null };
                }
            }
        }
    }

    [Theory]
    [InlineData(What.Bill)]
    [InlineData(What.Pay)]
    [InlineData(What.Transfer)]
    [InlineData(What.Savings)]
    [InlineData(What.Savings, true)]
    [InlineData(What.Card)]
    [InlineData(What.CardCarried)]
    [InlineData(What.CardCarried, true)]
    [InlineData(What.Loan)]
    [InlineData(What.Loan, true)]
    [InlineData(What.InterestOnly)]
    [InlineData(What.LoanWithoutTerms)]
    public async Task Each_payment_and_charge_is_counted_once_however_far_the_files_go(What what, bool interestDay = false)
    {
        var start = Cases(what, interestDay).First().Start;
        await using var host = fixture.OnNewDatabase(start);
        using var home = await CreateAsync(fixture, host);
        var wrong = new List<string>();
        foreach (var one in Cases(what, interestDay))
        {
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            await using var undone = await db.Database.BeginTransactionAsync(Ct);
            var (everyday, other, item) = await StoreAsync(db, Guid.Parse(home.Alex.Id), one);
            var built = (await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(start, Ct)).Until(End);
            var result = Forecaster.Run(built.Plan);

            foreach (var day in one.What == What.LoanWithoutTerms ? new[] { start } : [start, new(2026, 12, 31), End])
            {
                var (cash, owed) = Expected(one, day);
                Check($"{day:dd MMM} cash", cash, Balance(everyday, day));
                if (other is { } id) Check($"{day:dd MMM} other", owed, Balance(id, day));
            }

            var named = built.Gaps.Where(g => g.ItemId == item && g.Kind is ForecastGapKind.LateIncome or ForecastGapKind.DueLeftOut).Select(g => g.Kind).ToList();
            Check("named as left out", LeftOut(one) ? 1 : 0, named.Count);

            void Check(string of, long expected, long actual)
            {
                if (expected != actual) wrong.Add($"{one}: {of} should be {expected} and is {actual}");
            }

            // Averages of what the files have besides aren't part of this.
            long Balance(Guid account, DateOnly day) => built.Plan.Accounts.Single(a => a.Id == account).OpeningCents
                + result.Events.Where(e => e.AccountId == account && e.Date <= day && (e.SourceId == item || (e.SourceId == other && what != What.LoanWithoutTerms))).Sum(e => e.AmountCents);
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong figures in {Cases(what, interestDay).Count()} cases:\n{string.Join("\n", wrong)}");
    }

    /// <summary>One nobody paid and nobody can be sure of: over 14 days late, or income that is late.</summary>
    private static bool LeftOut(Case one) => one.Paid is null
        && (one.Due == one.At(10) ? one.What is not (What.Card or What.CardCarried) : one is { What: What.Pay, Own: File.Current } && one.Due == one.At(20));

    /// <summary>
    /// When a payment is made with everything known. One that nobody has shown is made on its due date when the files are old, and
    /// on the first day when it is late.
    /// </summary>
    private static DateOnly? PaidOn(Case one)
    {
        var bothOld = one.Own == File.Old && (one.Other == File.Old || !HasOther(one.What));
        if (LeftOut(one) || (one.What is What.Card or What.CardCarried && one.Due == one.At(10))) return null;
        // Nothing shows one that came on the first day but for the next days until it is due.
        var paid = one.Paid == one.Start && one.Due > one.Start ? one.Due : one.Paid is { } day && !bothOld ? day : one.Paid is null && one.Due < one.Start && !bothOld ? one.Start : one.Due;
        // The repayments ahead of a loan without terms are left out.
        return one.What == What.LoanWithoutTerms && paid >= one.Start && one.Due >= one.Start ? null : paid;
    }

    /// <summary>The balances at the close of a day with everything known.</summary>
    private static (long Cash, long Other) Expected(Case one, DateOnly day)
    {
        var (amount, first, next) = (AmountOf(one.What), PaidOn(one), one.Due.AddMonths(1));
        var (cash, other) = (Everyday, OpeningOf(one.What) - 100);
        if (one.RateBp > 0) return (cash - Paid() * amount - (one.What == What.InterestOnly && next <= day ? -Charges(one, next)[^1].Cents - amount : 0), Nights(one, day).Balance);
        // A card is paid off once, whichever month that is.
        var times = one.What == What.Card ? Math.Min(1, Paid()) : Paid();
        return one.What == What.Pay ? (cash + times * amount, other) : (cash - times * amount, other + times * amount);

        int Paid() => (first <= day ? 1 : 0) + (next <= day ? 1 : 0);
    }

    private static IReadOnlyList<(DateOnly On, long Cents)> Charges(Case one, DateOnly until) => Nights(one, until).Interest;

    /// <summary>
    /// The other account night by night. What is owed is charged on its day, before that day's payment, for the nights before it.
    /// Savings are paid at the close of the month's last day, for that night too.
    /// </summary>
    private static (long Balance, IReadOnlyList<(DateOnly On, long Cents)> Interest) Nights(Case one, DateOnly until)
    {
        var (saves, amount, first, next) = (one.What == What.Savings, AmountOf(one.What), PaidOn(one), one.Due.AddMonths(1));
        var (balance, nights, interest) = (OpeningOf(one.What), 0L, new List<(DateOnly, long Cents)>());
        // From the last interest that every file has: what an old one shows ends on 16 November.
        var from = saves ? new DateOnly(2026, 11, 1) : one.ChargeDay == 15 ? new(2026, 11, 15) : new(2026, 10, 28);
        for (var date = from; date <= until; date = date.AddDays(1))
        {
            if (!saves && date > from && date.Day == one.ChargeDay) Interest(date);
            if (date == LoanOldEnds) balance -= 100;
            if (date == first) balance += amount;
            if (date == next) balance += one.What == What.InterestOnly ? -interest[^1].Cents : amount;
            nights += balance;
            if (saves && date.AddDays(1).Day == 1) Interest(date);
        }

        return (balance, interest);

        void Interest(DateOnly on)
        {
            var cents = (long)Math.Round((decimal)nights * one.RateBp / 3_650_000, MidpointRounding.AwayFromZero);
            interest.Add((on, cents));
            (balance, nights) = (balance + cents, 0);
        }
    }

    [Fact]
    public async Task A_change_from_today_leaves_what_was_already_owed()
    {
        await using var host = fixture.OnNewDatabase(Start);
        using var home = await CreateAsync(fixture, host);
        var plan = await PlanAsync(host, home, new(What.Bill, new(2026, 12, 23), null, File.Current, File.Current));
        var rent = plan.Flows[0].Id;

        // $2,150.00 due on 23 December is late, and the next is on 23 January.
        Assert.Equal([(Start, -215_000L), (new(2027, 1, 23), -215_000L)], Bills());
        Assert.Equal([(Start, -215_000L), (new(2027, 1, 23), -300_000L)], Bills(new ChangeFlow(Guid.NewGuid(), rent, Start, 300_000, null)));
        Assert.Equal([(Start, -215_000L)], Bills(new EndFlow(Guid.NewGuid(), rent, Start)));

        IEnumerable<(DateOnly, long)> Bills(params Prospera.Forecasting.Change[] changes) =>
            Forecaster.Run(ScenarioApplier.Apply(plan, changes).Plan).Events.Where(e => e.SourceId == rent).Select(e => (e.Date, e.AmountCents));
    }

    [Fact]
    public async Task A_transfer_that_left_long_ago_and_never_arrived_is_named()
    {
        await using var host = fixture.OnNewDatabase(Start);
        using var home = await CreateAsync(fixture, host);
        async Task<(long, int)> ArrivedAsync(int day)
        {
            BuiltPlan? built = null;
            var plan = await PlanAsync(host, home, new(What.Transfer, new(2026, 12, day), new(2026, 12, day), File.Current, File.WithoutIt), b => built = b);
            var savings = plan.Accounts.Single(a => a.Type == AccountType.Savings).Id;
            return (Forecaster.Run(plan).Events.Where(e => e.AccountId == savings && e.Date == Start).Sum(e => e.AmountCents), built!.Gaps.Count(g => g.Kind == ForecastGapKind.DueLeftOut));
        }

        // 14 days before 28 December, and 15.
        Assert.Equal((230_000L, 0), await ArrivedAsync(14));
        Assert.Equal((0L, 1), await ArrivedAsync(13));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task A_loan_repayment_up_to_seven_days_early_is_for_its_due_date(int days)
    {
        await using var host = fixture.OnNewDatabase(Start);
        using var home = await CreateAsync(fixture, host);
        var plan = await PlanAsync(host, home, new(What.Loan, Start, Start.AddDays(-days), File.Current, File.Current));

        var repaid = Forecaster.Run(plan).Events.Where(e => e.Kind == EventKind.Repayment).Select(e => e.Date);

        Assert.Equal(days <= 7 ? [new(2027, 1, 28)] : [Start, new(2027, 1, 28)], repaid);
    }

    [Theory]
    [InlineData(4, 8, 1)]
    [InlineData(5, 7, 1)]
    [InlineData(7, 7, 1)]   // both on the 22nd
    [InlineData(5, 5, 2)]   // only one since the 15th: it is two days late for the 22nd
    public async Task A_weekly_repayment_is_early_when_the_date_before_has_its_own(int days, int before, int repayments)
    {
        await using var host = fixture.OnNewDatabase(Start);
        using var home = await CreateAsync(fixture, host);
        var due = Start.AddDays(1);
        var plan = await PlanAsync(host, home, new(What.Loan, due, due.AddDays(-days), File.Current, File.Current), more: async (db, loan) =>
        {
            (await db.AccountTerms.FindAsync([loan], Ct))!.RepaymentFrequency = Frequency.Weekly;
            if (before != days || days == 7) db.Transactions.Add(new() { Id = Guid.NewGuid(), AccountId = loan, Date = due.AddDays(-before), AmountCents = 390_000, Description = "REPAID", MatchText = "REPAID" });
            await db.SaveChangesAsync(Ct);
        });

        // Due on 29 December and 5 January.
        Assert.Equal(repayments, Forecaster.Run(plan).Events.Count(e => e.Kind == EventKind.Repayment && e.Date <= new DateOnly(2027, 1, 5)));
    }

    /// <summary>The plan of a case, whose records are gone again afterwards.</summary>
    private static async Task<Prospera.Forecasting.Plan> PlanAsync(ProsperaFactory host, Household home, Case one, Action<BuiltPlan>? see = null, Func<ProsperaDbContext, Guid, Task>? more = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        await using var undone = await db.Database.BeginTransactionAsync(Ct);
        var (_, other, _) = await StoreAsync(db, Guid.Parse(home.Alex.Id), one);
        if (more is not null) await more(db, other!.Value);
        var built = (await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Start, Ct)).Until(End);
        see?.Invoke(built);
        return built.Plan;
    }

    private static async Task<(Guid Everyday, Guid? Other, Guid Item)> StoreAsync(ProsperaDbContext db, Guid person, Case one)
    {
        var (what, amount) = (one.What, AmountOf(one.What));
        var everyday = Account("Everyday", AccountKind.Transaction, Everyday, new(2026, 11, 1));
        // Every other day $7 out and in again, so that a fortnight without any is unusual. No other amount is that, or it would look like a transfer.
        for (var day = new DateOnly(2026, 11, 2); day < one.Start && (one.Own == File.Current || day <= one.At(12)); day = day.AddDays(day == one.Start.AddDays(-2) ? 1 : 2)) Both(everyday, day, 700);

        AccountEntity? other = null;
        if (HasOther(what))
        {
            var kind = what switch { What.Transfer or What.Savings => AccountKind.Savings, What.Card or What.CardCarried => AccountKind.CreditCard, _ => AccountKind.Mortgage };
            other = Account("Other", kind, OpeningOf(what), new(2026, 11, 15));
            Transaction(other, LoanOldEnds, -100, "FEE");
            if (one.Other != File.Old)
            {
                foreach (var (on, cents) in one.RateBp > 0 ? Charges(one, one.Start.AddDays(-1)) : []) Transaction(other, on, cents, "INTEREST");
                Both(other, one.Start.AddDays(-1), 1);
            }
        }

        if (one.Paid is { } paid)
        {
            if (one.Own == File.Current) Transaction(everyday, paid, what == What.Pay ? amount : -amount, "THEPAYMENT");
            if (other is not null && one.Other == File.Current) Transaction(other, paid, amount, "THEPAYMENT");
        }

        if (other is not null && what is not (What.Transfer or What.LoanWithoutTerms))
        {
            List<AccountRateStepEntity> steps = [new() { From = new(2026, 1, 1), RateBp = one.RateBp }];
            db.AccountTerms.Add(what switch
            {
                What.Savings => new() { AccountId = other.Id, Kind = TermsKind.Savings, RateSteps = steps, BonusBp = 0, BonusRule = Contracts.V1.BonusRule.Never },
                What.Card or What.CardCarried => new()
                {
                    AccountId = other.Id, Kind = TermsKind.Card, PaidFromAccountId = everyday.Id, StatementDay = what == What.Card ? 5 : one.ChargeDay, DueDay = one.Due.Day, PaidInFull = what == What.Card,
                    CardRateBp = 2_000, SetPaymentCents = what == What.Card ? 0 : amount,
                },
                _ => new()
                {
                    AccountId = other.Id, Kind = TermsKind.Loan, PaidFromAccountId = everyday.Id, ChargeDay = one.ChargeDay, TermEnds = new(2056, 12, one.Due.Day), RateSteps = steps,
                    RepaymentType = what == What.Loan ? RepaymentType.PrincipalAndInterest : RepaymentType.InterestOnly, RepaymentFrequency = Frequency.Monthly, FirstRepayment = one.Due,
                    SetRepaymentCents = what == What.Loan ? amount : 0,
                },
            });
        }

        var item = new RecurringItemEntity
        {
            Id = Guid.NewGuid(), Name = "The payment", AccountId = everyday.Id, OtherAccountId = other?.Id, Frequency = Prospera.Forecasting.Frequency.Monthly, FirstDue = one.Due, MatchText = "THEPAYMENT",
            Kind = what switch { What.Bill => RecurringKind.Bill, What.Pay => RecurringKind.Income, _ => RecurringKind.Transfer },
            Amounts = [new() { From = one.Due, AmountCents = what == What.Pay ? amount : -amount }],
        };
        if (other is null) item.CategoryId = db.Categories.First(c => c.Kind == (what == What.Pay ? CategoryKind.Income : CategoryKind.Spending)).Id;
        db.RecurringItems.Add(item);
        await db.SaveChangesAsync(Ct);
        return (everyday.Id, other?.Id, item.Id);

        AccountEntity Account(string name, AccountKind kind, long opening, DateOnly on)
        {
            var account = new AccountEntity
            {
                Id = Guid.NewGuid(), Name = name, Institution = "", Kind = kind, Source = BalanceSource.Transactions, OpeningDate = on, OpeningBalanceCents = opening,
                Shares = [new() { PersonId = person, BasisPoints = 10_000 }],
            };
            db.Accounts.Add(account);
            return account;
        }

        void Both(AccountEntity account, DateOnly day, long cents)
        {
            Transaction(account, day, cents, "IN");
            Transaction(account, day, -cents, "OUT");
        }

        void Transaction(AccountEntity account, DateOnly day, long cents, string text) =>
            db.Transactions.Add(new() { Id = Guid.NewGuid(), AccountId = account.Id, Date = day, AmountCents = cents, Description = text, MatchText = text });
    }
}
