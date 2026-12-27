using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Infrastructure;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class AccountApiTests(ProsperaFixture fixture)
{
    private async Task<long?> BalanceAsOfAsync(Account account, DateOnly date)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var balances = await scope.ServiceProvider.GetRequiredService<AccountBalances>().AsOfAsync(date, TestContext.Current.CancellationToken);
        return balances.TryGetValue(Guid.Parse(account.Id), out var cents) ? cents : null;
    }

    private static string? Field(System.Text.Json.JsonElement refusal) =>
        refusal.GetProperty("details")[0].GetProperty("fieldViolations")[0].GetProperty("field").GetString();

    [Fact]
    public async Task An_account_reads_back_as_it_was_saved()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewJointAccount(AccountKind.Offset, 123_45);
        request.Name = "  Joint offset ";
        request.Institution = "Invented Bank";
        request.LastFour = "0042";

        var created = await home.AddAsync(request);

        Assert.Equal("Joint offset", created.Name);
        Assert.Equal("Invented Bank", created.Institution);
        Assert.Equal("0042", created.LastFour);
        Assert.Equal(BalanceSource.Transactions, created.Source);
        Assert.Equal(request.OpeningDate, created.OpeningDate);
        Assert.Equal(request.Owners, created.Owners);
        Assert.Equal(123_45, created.BalanceCents);
        Assert.Equal(created, await home.AccountAsync(created.Id));
        Assert.Contains(created, (await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts);
    }

    [Theory]
    [InlineData(5000, 4999)]
    [InlineData(5000, 5001)]
    [InlineData(10000, 0)]
    [InlineData(10001, -1)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public async Task Shares_must_total_10000(int alex, int sam)
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewJointAccount();
        (request.Owners[0].BasisPoints, request.Owners[1].BasisPoints) = (alex, sam);

        var refusal = await home.PostRawAsync("/prospera/v1/accounts", request).AssertRefusedAsync(StatusCode.InvalidArgument);

        Assert.Equal("owners", Field(refusal));
    }

    [Fact]
    public async Task Owners_must_be_different_people_who_exist()
    {
        using var home = await CreateAsync(fixture);
        var twice = home.NewJointAccount();
        twice.Owners[1].PersonId = home.Alex.Id;
        var unknown = home.NewJointAccount();
        unknown.Owners[1].PersonId = Guid.NewGuid().ToString();
        var nobody = home.NewAccount();
        nobody.Owners.Clear();

        foreach (var request in new[] { twice, unknown, nobody })
        {
            Assert.Equal("owners", Field(await home.PostRawAsync("/prospera/v1/accounts", request).AssertRefusedAsync(StatusCode.InvalidArgument)));
        }
    }

    [Fact]
    public async Task Debt_kinds_default_to_negative_help_text_but_accept_credit()
    {
        using var home = await CreateAsync(fixture);

        var owed = await home.AddAsync(AccountKind.CreditCard, -500_00);
        var inCredit = await home.AddAsync(AccountKind.CreditCard, 20_00);
        var everyday = await home.AddAsync(AccountKind.Transaction, 20_00);

        Assert.True(owed.IsDebt);
        Assert.True(inCredit.IsDebt);
        Assert.Equal(20_00, inCredit.BalanceCents);
        Assert.False(everyday.IsDebt);
    }

    [Theory]
    [InlineData(AccountKind.Savings, BalanceSource.Values)]
    [InlineData(AccountKind.Super, BalanceSource.Transactions)]
    [InlineData(AccountKind.Mortgage, BalanceSource.Unspecified)]
    public async Task A_kind_takes_only_its_own_sources(AccountKind kind, BalanceSource source)
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(kind);
        request.Source = source;

        Assert.Equal("source", Field(await home.PostRawAsync("/prospera/v1/accounts", request).AssertRefusedAsync(StatusCode.InvalidArgument)));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("last_four")]
    [InlineData("opening_date")]
    [InlineData("opening_balance_cents")]
    public async Task A_wrong_field_is_named(string field)
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount();
        switch (field)
        {
            case "name": request.Name = " "; break;
            case "last_four": request.LastFour = "12a4"; break;
            case "opening_date": request.OpeningDate = Day(2026, 2, 30); break;
            default: request.OpeningBalanceCents = Fields.MaxCents + 1; break;
        }

        Assert.Equal(field, Field(await home.PostRawAsync("/prospera/v1/accounts", request).AssertRefusedAsync(StatusCode.InvalidArgument)));
    }

    [Fact]
    public async Task Source_is_fixed_once_values_exist()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(AccountKind.Mortgage);
        request.Source = BalanceSource.Values;
        var loan = await home.AddAsync(request);

        var edit = Edit(loan);
        edit.Source = BalanceSource.Transactions;
        loan = await home.PutAsync<Account>($"/prospera/v1/accounts/{loan.Id}", edit);
        Assert.Equal(BalanceSource.Transactions, loan.Source);

        await home.RecordAsync(loan, Day(2026, 2, 1), -100);
        edit = Edit(loan);
        edit.Source = BalanceSource.Values;
        await home.PutRawAsync($"/prospera/v1/accounts/{loan.Id}", edit).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Closing_needs_zero()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 100);
        var close = new CloseAccountRequest { Version = account.Version };
        await home.PostRawAsync($"/prospera/v1/accounts/{account.Id}:close", close).AssertRefusedAsync(StatusCode.FailedPrecondition);

        var edit = Edit(account);
        edit.OpeningBalanceCents = 0;
        var closed = await home.CloseAsync(await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit));

        Assert.NotNull(closed.ClosedOn);
        Assert.DoesNotContain((await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts, a => a.Id == account.Id);
        Assert.Contains((await home.GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true")).Accounts, a => a.Id == account.Id);
    }

    [Fact]
    public async Task Closing_a_value_account_needs_a_last_value_of_zero_and_nothing_later()
    {
        using var home = await CreateAsync(fixture);
        var car = await home.AddAsync(AccountKind.Vehicle);
        await home.RecordAsync(car, Day(2026, 2, 1), 9_000_00);
        await home.RecordAsync(car, Day(2026, 5, 1), 0);
        await home.RecordAsync(car, Day(2026, 6, 1), 0);
        CloseAccountRequest On(int month) => new() { Version = car.Version, ClosedOn = Day(2026, month, 1) };

        await home.PostRawAsync($"/prospera/v1/accounts/{car.Id}:close", On(4)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/prospera/v1/accounts/{car.Id}:close", On(5)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostAsync<Account>($"/prospera/v1/accounts/{car.Id}:close", On(6));

        Assert.Equal(9_000_00, await BalanceAsOfAsync(car, new DateOnly(2026, 4, 30)));
        Assert.Equal(0, await BalanceAsOfAsync(car, new DateOnly(2026, 6, 1)));
        Assert.Null(await BalanceAsOfAsync(car, new DateOnly(2026, 6, 2)));
    }

    [Fact]
    public async Task Closed_account_refuses_changes()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await home.RecordAsync(account, Day(2026, 2, 1), 0);
        account = await home.CloseAsync(account);
        var url = $"/prospera/v1/accounts/{account.Id}";

        await home.PutRawAsync(url, Edit(account)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"{url}:close", new CloseAccountRequest { Version = account.Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PutRawAsync($"{url}/values", new RecordValueRequest { Date = Day(2026, 2, 2) }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.DeleteRawAsync($"{url}/values?date.year=2026&date.month=2&date.day=1").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.DeleteRawAsync(url).AssertRefusedAsync(StatusCode.FailedPrecondition);

        var open = await home.PostAsync<Account>($"{url}:reopen", new ReopenAccountRequest { Version = account.Version });
        Assert.Null(open.ClosedOn);
        await home.RecordAsync(open, Day(2026, 2, 2), 0);
    }

    [Fact]
    public async Task Stale_version_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var opened = await home.AddAsync(home.NewJointAccount());

        // Only the shares change, which are rows of their own: the account's version must move all the same.
        var edit = Edit(opened);
        (edit.Owners[0].BasisPoints, edit.Owners[1].BasisPoints) = (7000, 3000);
        var changed = await home.PutAsync<Account>($"/prospera/v1/accounts/{opened.Id}", edit);

        Assert.NotEqual(opened.Version, changed.Version);
        await home.PutRawAsync($"/prospera/v1/accounts/{opened.Id}", Edit(opened)).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostRawAsync($"/prospera/v1/accounts/{opened.Id}:close", new CloseAccountRequest { Version = opened.Version }).AssertRefusedAsync(StatusCode.Aborted);
        Assert.Equal(changed, await home.AccountAsync(opened.Id));
    }

    [Fact]
    public async Task Same_date_value_replaces()
    {
        using var home = await CreateAsync(fixture);
        var fund = await home.AddAsync(AccountKind.Super);

        // Both at once, then once more.
        await Task.WhenAll(home.RecordAsync(fund, Day(2026, 3, 1), 100), home.RecordAsync(fund, Day(2026, 3, 1), 200));
        await home.RecordAsync(fund, Day(2026, 3, 1), 300);

        var value = Assert.Single((await home.GetAsync<ListValuesResponse>($"/prospera/v1/accounts/{fund.Id}/values")).Values);
        Assert.Equal(300, value.AmountCents);
        Assert.False(value.HasCalculatedCents);
    }

    [Fact]
    public async Task Values_hold_until_the_next()
    {
        using var home = await CreateAsync(fixture);
        var fund = await home.AddAsync(AccountKind.Super);
        Assert.False(fund.HasBalanceCents);
        await home.RecordAsync(fund, Day(2026, 3, 10), 100);
        await home.RecordAsync(fund, Day(2026, 5, 10), 200);

        Assert.Null(await BalanceAsOfAsync(fund, new DateOnly(2026, 3, 9)));
        Assert.Equal(100, await BalanceAsOfAsync(fund, new DateOnly(2026, 3, 10)));
        Assert.Equal(100, await BalanceAsOfAsync(fund, new DateOnly(2026, 5, 9)));
        Assert.Equal(200, await BalanceAsOfAsync(fund, new DateOnly(2026, 5, 10)));

        fund = await home.AccountAsync(fund.Id);
        Assert.Equal(200, fund.BalanceCents);
        Assert.Equal(Day(2026, 5, 10), fund.ValueDate);

        using var deleted = await home.DeleteRawAsync($"/prospera/v1/accounts/{fund.Id}/values?date.year=2026&date.month=5&date.day=10");
        Assert.True(deleted.IsSuccessStatusCode);
        Assert.Equal(100, (await home.AccountAsync(fund.Id)).BalanceCents);
    }

    [Fact]
    public async Task A_statement_balance_never_changes_the_calculated_one()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 500);

        var value = await home.RecordAsync(account, Day(2026, 2, 1), 700);

        Assert.Equal((700, 500), (value.AmountCents, value.CalculatedCents));
        Assert.Equal(500, (await home.AccountAsync(account.Id)).BalanceCents);
        Assert.Equal(value, Assert.Single((await home.GetAsync<ListValuesResponse>($"/prospera/v1/accounts/{account.Id}/values")).Values));
        Assert.Equal("date", Field(await home.PutRawAsync($"/prospera/v1/accounts/{account.Id}/values", new RecordValueRequest { Date = Day(2025, 12, 31) })
            .AssertRefusedAsync(StatusCode.InvalidArgument)));
    }

    [Fact]
    public async Task Only_an_empty_account_can_be_deleted()
    {
        using var home = await CreateAsync(fixture);
        var empty = await home.AddAsync();
        var used = await home.AddAsync();
        await home.RecordAsync(used, Day(2026, 2, 1), 0);

        await home.Client.CallAsync<DeleteAccountResponse>(HttpMethod.Delete, $"/prospera/v1/accounts/{empty.Id}");
        await home.DeleteRawAsync($"/prospera/v1/accounts/{used.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);

        await home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/accounts/{empty.Id}").AssertRefusedAsync(StatusCode.NotFound);
        Assert.Equal(["deleted", "created"], (await home.ChangesAsync(empty.Id)).Select(c => c.Action));
    }

    [Fact]
    public async Task Someone_who_owns_an_account_cannot_be_deleted()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(home.NewJointAccount());

        await home.DeleteRawAsync($"/prospera/v1/people/{home.Sam.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);

        await home.Client.CallAsync<DeleteAccountResponse>(HttpMethod.Delete, $"/prospera/v1/accounts/{account.Id}");
        await home.Client.CallAsync<DeletePersonResponse>(HttpMethod.Delete, $"/prospera/v1/people/{home.Sam.Id}");
    }

    [Fact]
    public async Task A_signin_linked_to_nobody_cannot_change_accounts()
    {
        using var home = await CreateAsync(fixture);
        using var stranger = await fixture.ApiClientAsync(Server.Auth.ProsperaRoles.Member, ProsperaFixture.NewSubject());

        await stranger.CallRawAsync(HttpMethod.Post, "/prospera/v1/accounts", home.NewAccount()).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }
}
