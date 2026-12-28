using System.Text.Json;
using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

public class ForecastTermsApiTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private const string AssumptionsUrl = "/prospera/v1/forecast/assumptions";

    private static string[] WrongFields(JsonElement refusal) =>
        [.. refusal.GetProperty("details")[0].GetProperty("fieldViolations").EnumerateArray().Select(v => v.GetProperty("field").GetString()!)];

    private static (string, string?, string?)[] Fields(Change change) =>
        [.. change.Fields.Select(f => (f.Field, f.HasOldValue ? f.OldValue : null, f.HasNewValue ? f.NewValue : null))];

    private static LoanTerms Loan(Account paidFrom, params Account[] offsets) => new()
    {
        Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 624 } },
        RepaymentType = RepaymentType.PrincipalAndInterest,
        TermEnds = Day(2053, 1, 1),
        RepaymentFrequency = Frequency.Monthly,
        FirstRepayment = Day(2026, 2, 1),
        SetRepaymentCents = 323600,
        PaidFromAccountId = paidFrom.Id,
        OffsetAccountIds = { offsets.Select(o => o.Id) },
        ChargeDay = 1,
    };

    /// <summary>Adds an account whose balance comes from transactions wherever its kind leaves a choice.</summary>
    private static Task<Account> AddAsync(Household home, AccountKind kind)
    {
        var request = home.NewAccount(kind);
        if (kind is AccountKind.Mortgage or AccountKind.CarLoan) request.Source = BalanceSource.Transactions;
        return home.AddAsync(request);
    }

    private static Task<AccountTerms> SetAsync(Household home, Account account, SetAccountTermsRequest request) =>
        home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{account.Id}/terms", request);

    private static async Task<string[]> RefusedAsync(Household home, Account account, SetAccountTermsRequest request) =>
        WrongFields(await home.PutRawAsync($"/prospera/v1/accounts/{account.Id}/terms", request).AssertRefusedAsync(StatusCode.InvalidArgument));

    [Fact]
    public async Task Every_kind_of_terms_round_trips()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, offset) = (await home.AddAsync(), await home.AddAsync(AccountKind.Offset));
        var interestOnly = Loan(everyday, offset);
        interestOnly.RepaymentType = RepaymentType.InterestOnly;
        interestOnly.InterestOnlyUntil = Day(2028, 1, 1);
        interestOnly.FixedUntil = Day(2027, 6, 30);
        (AccountKind, SetAccountTermsRequest)[] all =
        [
            (AccountKind.Mortgage, new() { Loan = interestOnly }),
            (AccountKind.Savings, new() { Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 50 } }, BonusBp = 425, BonusRule = BonusRule.WhenBalanceGrew } }),
            (AccountKind.CreditCard, new() { Card = new() { RateBp = 2099, StatementDay = 20, DueDay = 14, SetPaymentCents = 20000, PaidFromAccountId = everyday.Id } }),
            (AccountKind.Shares, new() { Growth = new() { YearlyRateBp = 600, IncomeYieldBp = 400, IncomePaidToAccountId = everyday.Id } }),
            (AccountKind.Vehicle, new() { Growth = new() { YearlyRateBp = -1500 } }),
        ];

        foreach (var (kind, request) in all)
        {
            var account = await AddAsync(home, kind);
            var url = $"/prospera/v1/accounts/{account.Id}/terms";
            Assert.Equal(new AccountTerms { AccountId = account.Id }, await home.GetAsync<AccountTerms>(url));

            var saved = await SetAsync(home, account, request);

            Assert.Equal(saved, await home.GetAsync<AccountTerms>(url));
            Assert.NotEqual(0u, saved.Version);
            // It says when each offset is one, too.
            if (request.Loan is { } asked) asked.OffsetPeriods = new() { Periods = { new OffsetPeriod { AccountId = offset.Id } } };
            Assert.Equal((request.Loan, request.Savings, request.Card, request.Growth), (saved.Loan, saved.Savings, saved.Card, saved.Growth));
            var removed = await SetAsync(home, account, new() { Version = saved.Version });
            Assert.Equal(new AccountTerms { AccountId = account.Id }, removed);
            Assert.Equal(removed, await home.GetAsync<AccountTerms>(url));
        }
    }

    [Fact]
    public async Task Loan_terms_on_a_savings_account_are_refused()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, savings) = (await home.AddAsync(), await home.AddAsync(AccountKind.Savings));

        Assert.Equal(["loan"], await RefusedAsync(home, savings, new() { Loan = Loan(everyday) }));
        Assert.Equal(["growth"], await RefusedAsync(home, everyday, new() { Growth = new() }));
    }

    [Fact]
    public async Task Offset_must_be_an_account_that_holds_cash_and_one_loans()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, offset, loan, other) = (await home.AddAsync(), await home.AddAsync(AccountKind.Offset), await AddAsync(home, AccountKind.Mortgage), await AddAsync(home, AccountKind.Mortgage));

        Assert.Equal(["offset_account_ids"], await RefusedAsync(home, loan, new() { Loan = Loan(everyday, other) }));
        Assert.Equal(["offset_account_ids"], await RefusedAsync(home, loan, new() { Loan = Loan(everyday, offset, offset) }));
        await SetAsync(home, loan, new() { Loan = Loan(everyday, offset) });
        // Counted against two loans, its balance would save interest twice.
        Assert.Equal(["offset_account_ids"], await RefusedAsync(home, other, new() { Loan = Loan(everyday, offset) }));
    }

    [Fact]
    public async Task Rate_steps_are_ordered_and_unique_by_date()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, loan) = (await home.AddAsync(), await AddAsync(home, AccountKind.Mortgage));
        var terms = Loan(everyday);
        terms.Rates.Insert(0, new RateStep { From = Day(2027, 7, 1), RateBp = 650 });

        var saved = await SetAsync(home, loan, new() { Loan = terms });
        Assert.Equal([624, 650], saved.Loan.Rates.Select(r => r.RateBp));

        terms.Rates.Add(new RateStep { From = Day(2027, 7, 1), RateBp = 675 });
        Assert.Equal(["rates[2].from"], await RefusedAsync(home, loan, new() { Version = saved.Version, Loan = terms }));
        terms.Rates.Clear();
        Assert.Equal(["rates"], await RefusedAsync(home, loan, new() { Version = saved.Version, Loan = terms }));

        // Only the rates change: one goes, one stays with a new rate, one is new.
        terms.Rates.Add(new RateStep { From = Day(2027, 7, 1), RateBp = 675 });
        terms.Rates.Add(new RateStep { From = Day(2028, 7, 1), RateBp = 700 });
        var changed = await SetAsync(home, loan, new() { Version = saved.Version, Loan = terms });
        Assert.NotEqual(saved.Version, changed.Version);
        Assert.Equal([675, 700], (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms")).Loan.Rates.Select(r => r.RateBp));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(5000, true)]
    [InlineData(5001, false)]
    public async Task Rate_is_between_0_and_5000_basis_points(int rate, bool allowed)
    {
        using var home = await CreateAsync(fixture);
        var savings = await home.AddAsync(AccountKind.Savings);
        var request = new SetAccountTermsRequest { Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = rate } } } };

        if (allowed) Assert.Equal(rate, (await SetAsync(home, savings, request)).Savings.Rates.Single().RateBp);
        else Assert.Equal(["rates[0].rate_bp"], await RefusedAsync(home, savings, request));
    }

    [Fact]
    public async Task Everything_wrong_with_terms_is_said_at_once()
    {
        using var home = await CreateAsync(fixture);
        var (loan, card, car) = (await AddAsync(home, AccountKind.CarLoan), await home.AddAsync(AccountKind.CreditCard), await home.AddAsync(AccountKind.Vehicle));

        Assert.Equal(
            ["charge_day", "first_repayment", "paid_from_account_id", "rates", "repayment_frequency", "repayment_type", "set_repayment_cents", "term_ends"],
            (await RefusedAsync(home, loan, new() { Loan = new() { ChargeDay = 32, SetRepaymentCents = -1, RepaymentFrequency = Frequency.Once } })).Order());
        Assert.Equal(["due_day", "paid_from_account_id", "set_payment_cents", "statement_day"],
            (await RefusedAsync(home, card, new() { Card = new() { PaidFromAccountId = card.Id } })).Order());
        Assert.Equal(["income_yield_bp"], await RefusedAsync(home, car, new() { Growth = new() { IncomeYieldBp = 1 } }));
    }

    [Fact]
    public async Task Terms_stop_counting_when_the_account_becomes_something_else()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(AccountKind.Savings);
        var saved = await SetAsync(home, account, new() { Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 475 } } } });
        var edit = Edit(account);
        edit.Kind = AccountKind.CreditCard;
        await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);

        var now = await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{account.Id}/terms");
        Assert.Equal((AccountTerms.TermsOneofCase.None, saved.Version), (now.TermsCase, now.Version));

        var card = new CardTerms { StatementDay = 1, DueDay = 15, PaidInFull = true, PaidFromAccountId = (await home.AddAsync()).Id };
        Assert.Equal(card, (await SetAsync(home, account, new() { Version = now.Version, Card = card })).Card);
    }

    [Fact]
    public async Task Accounts_that_terms_name_cannot_be_deleted_and_closed_ones_cannot_change()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, loan) = (await home.AddAsync(), await AddAsync(home, AccountKind.Mortgage));
        var saved = await SetAsync(home, loan, new() { Loan = Loan(everyday) });

        await home.DeleteRawAsync($"/prospera/v1/accounts/{everyday.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        var closed = await home.CloseAsync(loan);
        await home.PutRawAsync($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Version = saved.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);

        // Its own terms go with it.
        await home.PostAsync<Account>($"/prospera/v1/accounts/{loan.Id}:reopen", new ReopenAccountRequest { Version = closed.Version });
        await home.Client.CallAsync<DeleteAccountResponse>(HttpMethod.Delete, $"/prospera/v1/accounts/{loan.Id}");
        await home.Client.CallAsync<DeleteAccountResponse>(HttpMethod.Delete, $"/prospera/v1/accounts/{everyday.Id}");
    }

    [Fact]
    public async Task Terms_changes_are_recorded()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, offset, loan) = (await home.AddAsync(), await home.AddAsync(AccountKind.Offset), await AddAsync(home, AccountKind.Mortgage));
        var terms = Loan(everyday, offset);
        var saved = await SetAsync(home, loan, new() { Loan = terms });
        terms.Rates.Add(new RateStep { From = Day(2027, 7, 1), RateBp = 650 });
        terms.SetRepaymentCents = 350000;
        saved = await SetAsync(home, loan, new() { Version = saved.Version, Loan = terms });
        // Saving without a change isn't one.
        Assert.Equal(saved, await SetAsync(home, loan, new() { Version = saved.Version, Loan = terms }));
        await SetAsync(home, loan, new() { Version = saved.Version });

        var recorded = await home.ChangesAsync(loan.Id);

        Assert.Equal(["terms_removed", "terms_changed", "terms_changed", "created"], recorded.Select(c => c.Action));
        Assert.All(recorded, c => Assert.Equal("account", c.RecordType));
        Assert.Equal(
            [("rates", "6.24% from 1 Jan 2026", "6.24% from 1 Jan 2026, 6.5% from 1 Jul 2027"), ("set_repayment_cents", "323600", "350000")],
            Fields(recorded[1]));
        Assert.Contains(("offset_accounts", null, "Test account"), Fields(recorded[2]));
    }

    [Fact]
    public async Task Two_loans_saved_at_once_cannot_share_an_offset()
    {
        using var home = await CreateAsync(fixture);
        var everyday = await home.AddAsync();
        for (var i = 0; i < 10; i++)
        {
            var (offset, one, other) = (await home.AddAsync(AccountKind.Offset), await AddAsync(home, AccountKind.Mortgage), await AddAsync(home, AccountKind.Mortgage));
            var saves = await Task.WhenAll(new[] { one, other }.Select(loan =>
                home.PutRawAsync($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = Loan(everyday, offset) })));

            // Whichever is second is told on the field, whether the check or the unique index finds it.
            Assert.Single(saves, s => s.IsSuccessStatusCode);
            var refused = Assert.Single(saves, s => !s.IsSuccessStatusCode);
            Assert.Equal(["offset_account_ids"], WrongFields(await Task.FromResult(refused).AssertRefusedAsync(StatusCode.InvalidArgument)));
        }
    }

    [Fact]
    public async Task A_closed_loan_gives_up_its_offset_account()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var (everyday, offset, kept) = (await home.AddAsync(), await home.AddAsync(AccountKind.Offset), await home.AddAsync(AccountKind.Offset));
        var (old, next) = (await AddAsync(home, AccountKind.Mortgage), await AddAsync(home, AccountKind.Mortgage));
        await SetAsync(home, old, new() { Loan = Loan(everyday, offset, kept) });
        Assert.Equal(["offset_account_ids"], await RefusedAsync(home, next, new() { Loan = Loan(everyday, offset) }));

        var closed = await home.CloseAsync(old);
        Assert.Equal([offset.Id], (await SetAsync(home, next, new() { Loan = Loan(everyday, offset) })).Loan.OffsetAccountIds);
        Assert.Equal([kept.Id], (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{old.Id}/terms")).Loan.OffsetAccountIds);
        Assert.Contains((await home.ChangesAsync(next.Id))[0].Fields, f => f.Field == "moved_from");
        Assert.Equal("offset_moved", (await home.ChangesAsync(old.Id))[0].Action);

        await home.PostAsync<Account>($"/prospera/v1/accounts/{old.Id}:reopen", new ReopenAccountRequest { Version = closed.Version });
        var terms = await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{old.Id}/terms");
        Assert.Equal([kept.Id], terms.Loan.OffsetAccountIds);
        await SetAsync(home, old, new() { Version = terms.Version, Loan = Loan(everyday, kept) });
        // Open again, it has no more claim to it than any other loan.
        Assert.Equal(["offset_account_ids"], await RefusedAsync(home, old, new() { Version = (await home.GetAsync<AccountTerms>($"/prospera/v1/accounts/{old.Id}/terms")).Version, Loan = Loan(everyday, kept, offset) }));

        var page = await browser.ReadPageAsync($"/prospera/changes?record_id={old.Id}");
        Assert.Contains("moved the offset account Test account from Test account, which is closed, to Test account", page);
        Assert.Contains("reopened Test account without its offset account Test account, now with Test account", page);
        Assert.Contains("Offset account taken from the closed loan", await browser.ReadPageAsync($"/prospera/changes?record_id={next.Id}"));

        // Closed and opened again with nothing moved, it says nothing about offsets.
        var again = await home.CloseAsync((await home.GetAsync<Account>($"/prospera/v1/accounts/{old.Id}")));
        await home.PostAsync<Account>($"/prospera/v1/accounts/{old.Id}:reopen", new ReopenAccountRequest { Version = again.Version });
        Assert.Equal(["closed_on"], (await home.ChangesAsync(old.Id))[0].Fields.Select(f => f.Field));
    }

    [Fact]
    public async Task Loans_taking_offsets_from_closed_ones_at_once_do_not_deadlock()
    {
        using var home = await CreateAsync(fixture);
        var everyday = await home.AddAsync();
        for (var i = 0; i < 8; i++)
        {
            var (a, b) = (await home.AddAsync(AccountKind.Offset), await home.AddAsync(AccountKind.Offset));
            var (one, two) = (await AddAsync(home, AccountKind.Mortgage), await AddAsync(home, AccountKind.Mortgage));
            foreach (var (loan, offset) in new[] { (one, a), (two, b) })
            {
                await SetAsync(home, loan, new() { Loan = Loan(everyday, offset) });
                await home.CloseAsync(loan);
            }

            // Two loans that want both, named in opposite orders.
            var (three, four) = (await AddAsync(home, AccountKind.Mortgage), await AddAsync(home, AccountKind.Mortgage));
            var saves = await Task.WhenAll(
                home.PutRawAsync($"/prospera/v1/accounts/{three.Id}/terms", new SetAccountTermsRequest { Loan = Loan(everyday, a, b) }),
                home.PutRawAsync($"/prospera/v1/accounts/{four.Id}/terms", new SetAccountTermsRequest { Loan = Loan(everyday, b, a) }));

            Assert.Single(saves, s => s.IsSuccessStatusCode);
            Assert.Equal(["offset_account_ids"], WrongFields(await Task.FromResult(saves.Single(s => !s.IsSuccessStatusCode)).AssertRefusedAsync(StatusCode.InvalidArgument)));
        }
    }

    [Fact]
    public async Task Stale_version_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, loan, property) = (await home.AddAsync(), await AddAsync(home, AccountKind.Mortgage), await home.AddAsync(AccountKind.Property));
        await SetAsync(home, loan, new() { Loan = Loan(everyday) });
        await home.PutRawAsync($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest { Loan = Loan(everyday) }).AssertRefusedAsync(StatusCode.Aborted);

        await home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{property.Id}/rental", new SetRentalDetailRequest());
        await home.PutRawAsync($"/prospera/v1/accounts/{property.Id}/rental", new SetRentalDetailRequest()).AssertRefusedAsync(StatusCode.Aborted);

        await home.PutAsync<PersonTax>($"/prospera/v1/people/{home.Alex.Id}/tax", new SetPersonTaxRequest { OtherDeductionsYearlyCents = 1 });
        await home.PutRawAsync($"/prospera/v1/people/{home.Alex.Id}/tax", new SetPersonTaxRequest()).AssertRefusedAsync(StatusCode.Aborted);

        var assumptions = await ResetAsync(home);
        await home.PutAsync<Assumptions>(AssumptionsUrl, new SetAssumptionsRequest { Assumptions = assumptions });
        await home.PutRawAsync(AssumptionsUrl, new SetAssumptionsRequest { Assumptions = assumptions }).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostRawAsync($"{AssumptionsUrl}:reset", new ResetAssumptionsRequest()).AssertRefusedAsync(StatusCode.Aborted);
        await ResetAsync(home);
    }

    [Fact]
    public async Task Rental_details_are_kept_for_a_property()
    {
        using var home = await CreateAsync(fixture);
        var (unit, other, loan, everyday) = (await home.AddAsync(AccountKind.Property), await home.AddAsync(AccountKind.Property), await AddAsync(home, AccountKind.Mortgage), await home.AddAsync());
        var url = $"/prospera/v1/accounts/{unit.Id}/rental";
        await home.Client.CallRawAsync(HttpMethod.Get, url).AssertRefusedAsync(StatusCode.NotFound);

        var saved = await home.PutAsync<RentalDetail>(url, new SetRentalDetailRequest { LoanAccountId = loan.Id, CapitalWorksYearlyCents = 520000 });
        // A property already held: its losses reduce other income unless the household says otherwise.
        Assert.Equal((loan.Id, 520000L, true), (saved.LoanAccountId, saved.CapitalWorksYearlyCents, saved.LossesReduceOtherIncome));
        Assert.Equal(saved, await home.GetAsync<RentalDetail>(url));
        saved = await home.PutAsync<RentalDetail>(url, new SetRentalDetailRequest { Version = saved.Version, LoanAccountId = loan.Id, CapitalWorksYearlyCents = 520000, LossesReduceOtherIncome = false });
        Assert.False(saved.LossesReduceOtherIncome);

        await home.PutRawAsync($"/prospera/v1/accounts/{everyday.Id}/rental", new SetRentalDetailRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Equal(["loan_account_id"], WrongFields(await home.PutRawAsync($"/prospera/v1/accounts/{other.Id}/rental", new SetRentalDetailRequest { LoanAccountId = loan.Id }).AssertRefusedAsync(StatusCode.InvalidArgument)));
        Assert.Equal(["capital_works_yearly_cents", "item_ids", "loan_account_id"], WrongFields(await home.PutRawAsync($"/prospera/v1/accounts/{other.Id}/rental",
            new SetRentalDetailRequest { LoanAccountId = everyday.Id, CapitalWorksYearlyCents = -1, ItemIds = { Guid.NewGuid().ToString() } }).AssertRefusedAsync(StatusCode.InvalidArgument)).Order());

        await home.DeleteRawAsync(url).AssertRefusedAsync(StatusCode.Aborted);
        await home.DeleteRawAsync($"{url}?version={saved.Version + 1}").AssertRefusedAsync(StatusCode.Aborted);
        await home.Client.CallAsync<ClearRentalDetailResponse>(HttpMethod.Delete, $"{url}?version={saved.Version}");
        await home.Client.CallRawAsync(HttpMethod.Get, url).AssertRefusedAsync(StatusCode.NotFound);
        Assert.Equal(["rental_removed", "rental_changed", "rental_changed", "created"], (await home.ChangesAsync(unit.Id)).Select(c => c.Action));
    }

    private static async Task<RecurringItem> AddItemAsync(Household home, Account account, RecurringKind kind = RecurringKind.Income, Person? earner = null, string name = "Salary") =>
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = kind, AccountId = account.Id, PersonId = earner?.Id ?? "", AmountCents = kind == RecurringKind.Income ? 345077 : -4312,
            CategoryId = (await home.AddCategoryAsync(kind: kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending)).Id,
            Frequency = Frequency.Fortnightly, FirstDue = Household.Day(2027, 1, 7), MatchText = name,
        });

    [Fact]
    public async Task Pay_details_are_kept_for_a_persons_income()
    {
        using var home = await CreateAsync(fixture);
        var (everyday, super) = (await home.AddAsync(), await home.AddAsync(AccountKind.Super));
        var salary = await AddItemAsync(home, everyday, earner: home.Alex);
        var url = $"/prospera/v1/recurring/{salary.Id}/pay";
        await home.Client.CallRawAsync(HttpMethod.Get, url).AssertRefusedAsync(StatusCode.NotFound);

        var saved = await home.PutAsync<PayDetail>(url, new SetPayDetailRequest { GrossYearlyCents = 11800000, NetPerPayCents = 345077, SacrificePerPayCents = 5000, SuperAccountId = super.Id });
        Assert.Equal((salary.Id, 11800000L, true, 345077L, 5000L, super.Id), (saved.ItemId, saved.GrossYearlyCents, saved.HasNetPerPayCents, saved.NetPerPayCents, saved.SacrificePerPayCents, saved.SuperAccountId));
        Assert.Equal(saved, await home.GetAsync<PayDetail>(url));
        await home.PutRawAsync(url, new SetPayDetailRequest { GrossYearlyCents = 1 }).AssertRefusedAsync(StatusCode.Aborted);

        // The payslip's figure isn't known, which is not the same as nothing.
        saved = await home.PutAsync<PayDetail>(url, new SetPayDetailRequest { Version = saved.Version, GrossYearlyCents = 11800000 });
        Assert.Equal((false, 0L, ""), (saved.HasNetPerPayCents, saved.SacrificePerPayCents, saved.SuperAccountId));

        await home.DeleteRawAsync(url).AssertRefusedAsync(StatusCode.Aborted);
        await home.DeleteRawAsync($"{url}?version={saved.Version + 1}").AssertRefusedAsync(StatusCode.Aborted);
        await home.Client.CallAsync<ClearPayDetailResponse>(HttpMethod.Delete, $"{url}?version={saved.Version}");
        await home.Client.CallRawAsync(HttpMethod.Get, url).AssertRefusedAsync(StatusCode.NotFound);
        await home.DeleteRawAsync(url).AssertRefusedAsync(StatusCode.NotFound);
        Assert.Equal(["pay_removed", "pay_changed", "pay_changed", "created"], (await home.ChangesAsync(salary.Id)).Select(c => c.Action));
    }

    [Fact]
    public async Task Pay_details_are_checked()
    {
        using var home = await CreateAsync(fixture);
        var everyday = await home.AddAsync();
        var url = $"/prospera/v1/recurring/{(await AddItemAsync(home, everyday, earner: home.Alex)).Id}/pay";

        async Task RefusedAsync(string[] fields, SetPayDetailRequest request) =>
            Assert.Equal(fields, WrongFields(await home.PutRawAsync(url, request).AssertRefusedAsync(StatusCode.InvalidArgument)).Order());

        await RefusedAsync(["gross_yearly_cents", "net_per_pay_cents", "sacrifice_per_pay_cents", "super_account_id"],
            new() { NetPerPayCents = -1, SacrificePerPayCents = -1, SuperAccountId = everyday.Id });
        // $118,000 is $4,538.46 a fortnight.
        await RefusedAsync(["net_per_pay_cents"], new() { GrossYearlyCents = 11800000, NetPerPayCents = 453847 });
        await RefusedAsync(["net_per_pay_cents"], new() { GrossYearlyCents = 11800000, NetPerPayCents = 453000, SacrificePerPayCents = 1000 });
        await RefusedAsync(["sacrifice_per_pay_cents"], new() { GrossYearlyCents = 11800000, SacrificePerPayCents = 453847 });

        await home.PutRawAsync($"/prospera/v1/recurring/{Guid.NewGuid()}/pay", new SetPayDetailRequest { GrossYearlyCents = 1 }).AssertRefusedAsync(StatusCode.NotFound);
        foreach (var other in new[] { await AddItemAsync(home, everyday), await AddItemAsync(home, everyday, RecurringKind.Bill) })
            await home.PutRawAsync($"/prospera/v1/recurring/{other.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 11800000 }).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Rent_and_costs_belong_to_one_rental()
    {
        using var home = await CreateAsync(fixture);
        var (unit, other, everyday) = (await home.AddAsync(AccountKind.Property), await home.AddAsync(AccountKind.Property), await home.AddAsync());
        var (rent, fees, salary) = (await AddItemAsync(home, everyday, name: "Rent"), await AddItemAsync(home, everyday, RecurringKind.Bill, name: "Agent"), await AddItemAsync(home, everyday, earner: home.Alex));
        await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{salary.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 11800000 });
        var url = $"/prospera/v1/accounts/{unit.Id}/rental";

        var saved = await home.PutAsync<RentalDetail>(url, new SetRentalDetailRequest { ItemIds = { rent.Id } });
        var both = await home.PutAsync<RentalDetail>(url, new SetRentalDetailRequest { Version = saved.Version, ItemIds = { rent.Id, fees.Id, fees.Id } });
        Assert.Equal(new[] { rent.Id, fees.Id }.Order(), both.ItemIds.Order());
        // The items are part of what a version covers.
        Assert.NotEqual(saved.Version, both.Version);
        Assert.Equal(both, await home.GetAsync<RentalDetail>(url));
        await home.PutRawAsync(url, new SetRentalDetailRequest { Version = saved.Version }).AssertRefusedAsync(StatusCode.Aborted);
        Assert.Contains((await home.ChangesAsync(unit.Id))[0].Fields, f => f.Field == "rent_and_costs" && f.NewValue == "Agent, Rent");

        foreach (var wrong in new[] { rent.Id, salary.Id, Guid.NewGuid().ToString(), "nothing" })
        {
            Assert.Equal(["item_ids"], WrongFields(await home.PutRawAsync($"/prospera/v1/accounts/{other.Id}/rental", new SetRentalDetailRequest { ItemIds = { wrong } })
                .AssertRefusedAsync(StatusCode.InvalidArgument)));
        }

        await home.PutAsync<RentalDetail>(url, new SetRentalDetailRequest { Version = both.Version, ItemIds = { fees.Id } });
        Assert.Equal([rent.Id], (await home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{other.Id}/rental", new SetRentalDetailRequest { ItemIds = { rent.Id } })).ItemIds);
    }

    [Fact]
    public async Task Other_deductions_are_kept_for_a_person()
    {
        using var home = await CreateAsync(fixture);
        var url = $"/prospera/v1/people/{home.Sam.Id}/tax";
        Assert.Equal(new PersonTax { PersonId = home.Sam.Id }, await home.GetAsync<PersonTax>(url));

        var saved = await home.PutAsync<PersonTax>(url, new SetPersonTaxRequest { OtherDeductionsYearlyCents = 45000 });

        Assert.Equal(45000, saved.OtherDeductionsYearlyCents);
        Assert.Equal(saved, await home.GetAsync<PersonTax>(url));
        Assert.Equal([("other_deductions_yearly_cents", "0", "45000")], Fields((await home.ChangesAsync(home.Sam.Id))[0]));
        Assert.Equal(["other_deductions_yearly_cents"], WrongFields(await home.PutRawAsync(url, new SetPersonTaxRequest { OtherDeductionsYearlyCents = -1 }).AssertRefusedAsync(StatusCode.InvalidArgument)));
        await home.PutRawAsync($"/prospera/v1/people/{Guid.NewGuid()}/tax", new SetPersonTaxRequest()).AssertRefusedAsync(StatusCode.NotFound);
        await home.DeleteRawAsync($"/prospera/v1/people/{home.Sam.Id}");
        await home.Client.CallRawAsync(HttpMethod.Get, url).AssertRefusedAsync(StatusCode.NotFound);
    }

    // The assumptions are one row for the whole tier, so each test that needs them starts and ends with the defaults.
    private static async Task<Assumptions> ResetAsync(Household home)
    {
        var now = await home.GetAsync<GetAssumptionsResponse>(AssumptionsUrl);
        return await home.PostAsync<Assumptions>($"{AssumptionsUrl}:reset", new ResetAssumptionsRequest { Version = now.Assumptions.Version });
    }

    [Fact]
    public async Task Defaults_are_the_specs()
    {
        using var home = await CreateAsync(fixture);
        await ResetAsync(home);

        var now = await home.GetAsync<GetAssumptionsResponse>(AssumptionsUrl);

        var specs = new Assumptions
        {
            Years = 5, InflationBp = 250, WageGrowthBp = 300, PropertyGrowthBp = 300, SharesGrowthBp = 600, SuperGrowthBp = 600,
            VehicleGrowthBp = -1500, SettlementMonth = 10, SettlementDay = 31,
        };
        Assert.Equal(specs, now.Assumptions);
        Assert.Equal(specs, now.Defaults);
    }

    [Fact]
    public async Task Reset_restores_defaults()
    {
        using var home = await CreateAsync(fixture);
        var defaults = await ResetAsync(home);
        var changed = defaults.Clone();
        (changed.Years, changed.InflationBp, changed.VehicleGrowthBp, changed.SettlementMonth, changed.SettlementDay) = (30, 325, -2000, 2, 28);

        var saved = await home.PutAsync<Assumptions>(AssumptionsUrl, new SetAssumptionsRequest { Assumptions = changed });
        changed.Version = saved.Version;
        Assert.Equal(changed, saved);
        var now = await home.GetAsync<GetAssumptionsResponse>(AssumptionsUrl);
        Assert.Equal((changed, defaults), (now.Assumptions, now.Defaults));

        await ResetAsync(home);

        Assert.Equal(defaults, (await home.GetAsync<GetAssumptionsResponse>(AssumptionsUrl)).Assumptions);
        var recorded = await home.ChangesAsync(AssumptionsEntity.OnlyId.ToString());
        Assert.Equal(["reset", "changed"], recorded.Take(2).Select(c => c.Action));
        Assert.Equal(
            [("years", "5", "30"), ("inflation", "2.5%", "3.25%"), ("vehicle_growth", "-15%", "-20%"), ("tax_settlement", "31 October", "28 February")],
            Fields(recorded[1]));
    }

    [Fact]
    public async Task Assumptions_out_of_range_are_refused()
    {
        using var home = await CreateAsync(fixture);
        var wrong = await ResetAsync(home);
        (wrong.Years, wrong.InflationBp, wrong.SharesGrowthBp, wrong.SettlementMonth, wrong.SettlementDay) = (2, -1, 5001, 2, 29);

        var refusal = await home.PutRawAsync(AssumptionsUrl, new SetAssumptionsRequest { Assumptions = wrong }).AssertRefusedAsync(StatusCode.InvalidArgument);

        Assert.Equal(["inflation_bp", "settlement_day", "shares_growth_bp", "years"], WrongFields(refusal).Order());
    }

    [Fact]
    public async Task Tax_table_lists_sources_and_standing()
    {
        using var home = await CreateAsync(fixture);

        var tables = (await home.GetAsync<ListTaxTablesResponse>("/prospera/v1/forecast/taxTables")).Tables;

        Assert.Equal([(2027, false), (2028, true)], tables.Select(t => (t.EndsIn, t.Assumed)));
        var first = tables[0];
        Assert.Equal([(0L, 0), (1820000L, 1500), (4500000L, 3000), (13500000L, 3700), (19000000L, 4500)], first.Brackets.Select(b => (b.OverCents, b.RateBp)));
        Assert.Equal(1400, tables[1].Brackets[1].RateBp);
        Assert.Equal([(0L, 70000L, 0), (3750000L, 70000L, 500), (4500000L, 32500L, 150), (6666700L, 0L, 0)], first.LowIncomeOffset.Select(b => (b.OverCents, b.OffsetCents, b.ReducedByBp)));
        Assert.Equal((200, 2801100L, 3501300L, 1000), (first.MedicareLevyBp, first.MedicareLowerCents, first.MedicareUpperCents, first.MedicareShadeInBp));
        Assert.Equal((1200, 27083000L, 3250000L, 1500), (first.SuperGuaranteeBp, first.MaximumContributionBaseCents, first.ConcessionalCapCents, first.ContributionsTaxBp));
        Assert.Equal((FigureStanding.Confirmed, FigureStanding.SeenInExtract, FigureStanding.CarriedForward),
            (first.BracketsSource.Standing, first.ConcessionalCapSource.Standing, tables[1].ConcessionalCapSource.Standing));
        Assert.Equal(("Medicare Levy Act 1986", "section 7(2)"), (first.MedicareShadeInSource.Law.Act, first.MedicareShadeInSource.Law.Section));
        Assert.Null(first.ConcessionalCapSource.Law);
        Assert.Equal((0L, 0L, null), (first.WorkingOffsetMaximumCents, first.WorkingOffsetIncomeOverCents, first.WorkingOffsetSource));
        Assert.Equal((25000L, 1820000L, FigureStanding.Confirmed), (tables[1].WorkingOffsetMaximumCents, tables[1].WorkingOffsetIncomeOverCents, tables[1].WorkingOffsetSource.Standing));
        Assert.All(tables, t => Assert.Equal((100000L, FigureStanding.Confirmed), (t.StandardDeductionCents, t.StandardDeductionSource.Standing)));
        foreach (var t in tables)
        {
            Assert.All([t.BracketsSource, t.MedicareLevySource, t.MedicareThresholdsSource, t.MedicareShadeInSource, t.LowIncomeOffsetSource, t.SuperGuaranteeSource,
                t.MaximumContributionBaseSource, t.ConcessionalCapSource, t.ContributionsTaxSource], source =>
            {
                Assert.StartsWith("https://www.ato.gov.au/", source.Url);
                Assert.Equal(Day(2026, 12, 25), source.CheckedOn);
            });
        }
    }

    [Fact]
    public async Task Needs_the_member_role()
    {
        using var nobody = await fixture.ApiClientAsync(ProsperaFixture.NoRole, ProsperaFixture.NewSubject());
        var id = Guid.NewGuid();
        foreach (var url in new[] { $"/prospera/v1/accounts/{id}/terms", $"/prospera/v1/accounts/{id}/rental", $"/prospera/v1/recurring/{id}/pay", $"/prospera/v1/people/{id}/tax", AssumptionsUrl, "/prospera/v1/forecast/taxTables" })
        {
            using var response = await nobody.CallRawAsync(HttpMethod.Get, url);
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task The_pages_client_reaches_each_route()
    {
        using var home = await CreateAsync(fixture);
        var api = new ProsperaApiClient(home.Client);
        var ct = TestContext.Current.CancellationToken;
        var property = await home.AddAsync(AccountKind.Property);
        await ResetAsync(home);

        var terms = await api.SetAccountTermsAsync(new() { AccountId = property.Id, Growth = new() { YearlyRateBp = 400 } }, ct);
        Assert.Equal(terms, await api.GetAccountTermsAsync(property.Id, ct));
        var rental = await api.SetRentalDetailAsync(new() { AccountId = property.Id }, ct);
        Assert.Equal(rental, await api.GetRentalDetailAsync(property.Id, ct));
        await api.ClearRentalDetailAsync(property.Id, rental.Version, ct);
        var tax = await api.SetPersonTaxAsync(new() { PersonId = home.Alex.Id, OtherDeductionsYearlyCents = 5 }, ct);
        Assert.Equal(tax, await api.GetPersonTaxAsync(home.Alex.Id, ct));
        var item = (await AddItemAsync(home, await home.AddAsync(), earner: home.Alex)).Id;
        var pay = await api.SetPayDetailAsync(new() { ItemId = item, GrossYearlyCents = 11800000 }, ct);
        Assert.Equal(pay, await api.GetPayDetailAsync(item, ct));
        await api.ClearPayDetailAsync(item, pay.Version, ct);
        await Assert.ThrowsAsync<Foyer.ApiNotFoundException>(() => api.GetPayDetailAsync(item, ct));
        var assumptions = (await api.GetAssumptionsAsync(ct)).Assumptions;
        assumptions.InflationBp = 300;
        assumptions = await api.SetAssumptionsAsync(assumptions, ct);
        Assert.Equal(250, (await api.ResetAssumptionsAsync(assumptions.Version, ct)).InflationBp);
        Assert.Equal(2, (await api.ListTaxTablesAsync(ct)).Count);
    }
}
