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
[Collection(ProsperaCollection.Name)]
public class RecordsJoinTests(ProsperaFixture fixture)
{
    private static readonly DateOnly Start = new(2026, 12, 28);
    private static readonly DateOnly End = new(2027, 1, 31);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum What { Bill, Pay, Transfer, Card, Loan, InterestOnly, LoanWithoutTerms }

    /// <summary>How far an account's file goes: to the start, to well before the payment, or to the start but without the payment.</summary>
    public enum File { Current, Old, WithoutIt }

    private sealed record Case(What What, DateOnly Due, DateOnly? Paid, File Own, File Other)
    {
        public override string ToString() => $"{What} due {Due:dd MMM}, paid {(Paid is { } p ? p.ToString("dd MMM") : "never")}, own file {Own}, other file {Other}";
    }

    private const long Everyday = 1_000_000;
    private static readonly DateOnly OldEnds = new(2026, 12, 12);
    private static readonly DateOnly LoanOldEnds = new(2026, 11, 16);

    private static bool HasOther(What what) => what is not (What.Bill or What.Pay);
    private static long AmountOf(What what) => what switch
    {
        What.Bill => 215_000, What.Pay => 250_000, What.Transfer => 230_000, What.Card => 300_000, What.Loan => 390_000, What.InterestOnly => 295_890, _ => 60_000,
    };

    /// <summary>What the other account begins with, before a fee of $1.00.</summary>
    private static long OpeningOf(What what) => what switch { What.Transfer => 500_100, What.Card => -299_900, What.LoanWithoutTerms => -1_999_900, _ => -59_999_900 };

    private static IEnumerable<Case> Cases(What what)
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
                    yield return new(what, new(2026, 12, due), paid is { } day ? new(2026, 12, day) : null, own, other);
                }
            }
        }
    }

    [Theory]
    [InlineData(What.Bill)]
    [InlineData(What.Pay)]
    [InlineData(What.Transfer)]
    [InlineData(What.Card)]
    [InlineData(What.Loan)]
    [InlineData(What.InterestOnly)]
    [InlineData(What.LoanWithoutTerms)]
    public async Task Each_payment_and_charge_is_counted_once_however_far_the_files_go(What what)
    {
        await using var host = fixture.OnNewDatabase(Start);
        using var home = await CreateAsync(fixture, host);
        var wrong = new List<string>();
        foreach (var one in Cases(what))
        {
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            await using var undone = await db.Database.BeginTransactionAsync(Ct);
            var (everyday, other, item) = await StoreAsync(db, Guid.Parse(home.Alex.Id), one);
            var built = await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Start, End, Ct);
            var result = Forecaster.Run(built.Plan);

            foreach (var day in one.What == What.LoanWithoutTerms ? new[] { Start } : [Start, new(2026, 12, 31), End])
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

        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong figures in {Cases(what).Count()} cases:\n{string.Join("\n", wrong)}");
    }

    /// <summary>One nobody paid and nobody can be sure of: over 14 days late, or income that is late.</summary>
    private static bool LeftOut(Case one) => one.Paid is null
        && (one.Due.Day == 10 ? one.What != What.Card : one is { What: What.Pay, Due.Day: 20, Own: File.Current });

    /// <summary>
    /// The balances with everything known: the payments on their days, and a loan's interest night by night on what was owed. One
    /// that nobody has shown is paid on its due date when the files are old, and on the first day when it is late.
    /// </summary>
    private static (long Cash, long Other) Expected(Case one, DateOnly day)
    {
        var amount = AmountOf(one.What);
        var bothOld = one.Own == File.Old && (one.Other == File.Old || !HasOther(one.What));
        DateOnly? first = one.Paid is { } paid && !bothOld ? paid : one.Paid is null && one.Due < Start && !bothOld ? Start : one.Due;
        // Nothing shows one that came on the first day but for the next days until it is due.
        if (one.Paid == Start && one.Due > Start) first = one.Due;
        if (LeftOut(one) || one is { What: What.Card, Due.Day: 10 }) first = null;
        // Both files are taken to be up to date by a loan without terms, whose own repayments ahead are left out.
        if (one.What == What.LoanWithoutTerms && first >= Start && one.Due >= Start) first = null;
        var next = one.Due.AddMonths(1);
        var (cash, other) = (Everyday, OpeningOf(one.What) - 100);
        if (one.What is not (What.Loan or What.InterestOnly))
        {
            if (first <= day) (cash, other) = Paid(cash, other, amount);
            // A card is paid off once, whichever month that is.
            if (next <= day && !(one.What == What.Card && first is not null)) (cash, other) = Paid(cash, other, amount);
            return (cash, other);
        }

        // 6% on what is owed at the close of each night, charged on the 15th before that day's payment.
        var (nights, charged) = (0L, 0L);
        for (var date = new DateOnly(2026, 11, 15); date <= day; date = date.AddDays(1))
        {
            if (date.Day == 15 && date.Month != 11)
            {
                var interest = (long)Math.Round(nights * 600m / 3_650_000, MidpointRounding.AwayFromZero);
                (other, nights, charged) = (other - interest, 0, interest);
            }

            if (date == first) (cash, other) = Paid(cash, other, amount);
            if (date == next) (cash, other) = Paid(cash, other, one.What == What.InterestOnly ? charged : amount);
            nights += date == new DateOnly(2026, 11, 15) ? -(other + 100) : -other;
        }

        return (cash, other);

        (long, long) Paid(long from, long to, long cents) => one.What == What.Pay ? (from + cents, to) : (from - cents, to + cents);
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

    /// <summary>The plan of a case, whose records are gone again afterwards.</summary>
    private static async Task<Prospera.Forecasting.Plan> PlanAsync(ProsperaFactory host, Household home, Case one, Action<BuiltPlan>? see = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        await using var undone = await db.Database.BeginTransactionAsync(Ct);
        await StoreAsync(db, Guid.Parse(home.Alex.Id), one);
        var built = await scope.ServiceProvider.GetRequiredService<PlanBuilder>().BuildAsync(Start, End, Ct);
        see?.Invoke(built);
        return built.Plan;
    }

    private static async Task<(Guid Everyday, Guid? Other, Guid Item)> StoreAsync(ProsperaDbContext db, Guid person, Case one)
    {
        var (what, amount) = (one.What, AmountOf(one.What));
        var everyday = Account("Everyday", AccountKind.Transaction, Everyday, new(2026, 11, 1));
        // Every other day a dollar out and in again, so that a fortnight without any is unusual.
        for (var day = new DateOnly(2026, 11, 2); day < Start && (one.Own == File.Current || day <= OldEnds); day = day.AddDays(day == Start.AddDays(-2) ? 1 : 2)) Both(everyday, day, 100);

        AccountEntity? other = null;
        if (HasOther(what))
        {
            var kind = what switch { What.Transfer => AccountKind.Savings, What.Card => AccountKind.CreditCard, _ => AccountKind.Mortgage };
            other = Account("Other", kind, OpeningOf(what), new(2026, 11, 15));
            Transaction(other, LoanOldEnds, -100, "FEE");
            var ends = one.Other == File.Old ? LoanOldEnds : Start.AddDays(-1);
            if (one.Other != File.Old)
            {
                if (what is What.Loan or What.InterestOnly)
                {
                    // 30 nights at 6%: the first is of a dollar less, and an early payment on the 14th saves one.
                    var debtNights = 30 * 60_000_000L - (one.Paid is { Day: 14 } ? amount : 0) - 100;
                    Transaction(other, new(2026, 12, 15), -(long)Math.Round(debtNights * 600m / 3_650_000, MidpointRounding.AwayFromZero), "INTEREST");
                }

                Both(other, ends, 1);
            }
        }

        if (one.Paid is { } paid)
        {
            if (one.Own == File.Current) Transaction(everyday, paid, what == What.Pay ? amount : -amount, "THEPAYMENT");
            if (other is not null && one.Other == File.Current) Transaction(other, paid, amount, "THEPAYMENT");
        }

        if (other is not null && what is What.Card or What.Loan or What.InterestOnly)
        {
            db.AccountTerms.Add(what == What.Card
                ? new() { AccountId = other!.Id, Kind = TermsKind.Card, PaidFromAccountId = everyday.Id, StatementDay = 5, DueDay = one.Due.Day, PaidInFull = true, CardRateBp = 2_000, SetPaymentCents = 0 }
                : new()
                {
                    AccountId = other!.Id, Kind = TermsKind.Loan, PaidFromAccountId = everyday.Id, ChargeDay = 15, TermEnds = new(2056, 12, one.Due.Day), RateSteps = [new() { From = new(2026, 1, 1), RateBp = 600 }],
                    RepaymentType = what == What.Loan ? RepaymentType.PrincipalAndInterest : RepaymentType.InterestOnly, RepaymentFrequency = Frequency.Monthly, FirstRepayment = one.Due,
                    SetRepaymentCents = what == What.Loan ? amount : 0,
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
