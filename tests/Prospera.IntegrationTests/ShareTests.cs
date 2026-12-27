using System.Net;
using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>What shares accounts hold, through the API and on the pages, where today is Monday 28 December 2026. Each test has a database of its own.</summary>
[Collection(ProsperaCollection.Name)]
public sealed class ShareTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private const long Unit = 100_000_000, Dollar = 1_000_000;
    private static readonly DateOnly Today = new(2026, 12, 28);
    private readonly ProsperaFactory host = fixture.OnNewDatabase(Today);
    private Household home = null!;
    private HttpClient browser = null!;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    private Task<Account> AddAccountAsync(BalanceSource source = BalanceSource.Holdings, string name = "Index funds")
    {
        var request = home.NewJointAccount(AccountKind.Shares);
        (request.Name, request.Source, request.OpeningDate) = (name, source, null);
        return home.AddAsync(request);
    }

    private async Task<Account> SwitchAsync(Account account, BalanceSource source)
    {
        var edit = Edit(await home.AccountAsync(account.Id));
        edit.Source = source;
        return await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);
    }

    private static NewSecurity Named(string code) => new() { Code = code, Name = $"{code} fund", Exchange = SecurityExchange.Asx, Kind = SecurityKind.Etf };

    private static CreateEntryRequest Entry(Account account, string code, HoldingEntryKind kind, Date date, long units, long cents, long? price = null)
    {
        var request = new CreateEntryRequest { AccountId = account.Id, NewSecurity = Named(code), Kind = kind, Date = date, UnitsE8 = units, AmountCents = cents };
        if (price is { } micros) request.PriceMicros = micros;
        return request;
    }

    private Task<HoldingEntry> AddAsync(CreateEntryRequest request) => home.PostAsync<HoldingEntry>("/prospera/v1/holdings/entries", request);

    private Task<ListHoldingsResponse> HoldingsAsync() => home.GetAsync<ListHoldingsResponse>("/prospera/v1/holdings");

    private async Task<IReadOnlyList<HoldingEntry>> EntriesAsync() => (await home.GetAsync<ListEntriesResponse>("/prospera/v1/holdings/entries")).Entries;

    private Task<GetNetWorthResponse> NetWorthAsync() => home.GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth");

    private Task<GetNetWorthHistoryResponse> HistoryAsync() => home.GetAsync<GetNetWorthHistoryResponse>("/prospera/v1/net-worth/history?range=HISTORY_RANGE_ALL");

    [Fact]
    public async Task Changing_over_moves_net_worth_by_nothing_and_can_be_undone()
    {
        await home.AddAsync(AccountKind.Transaction, 1_234_56);
        var account = await AddAccountAsync(BalanceSource.Values);
        await home.RecordAsync(account, Day(2026, 11, 1), 9_000_00);
        await home.RecordAsync(account, Day(2026, 12, 20), 10_000_00);
        var (worth, history) = (await NetWorthAsync(), await HistoryAsync());

        // Before anything is entered, its last value still stands.
        account = await SwitchAsync(account, BalanceSource.Holdings);
        Assert.Equal(10_000_00, account.BalanceCents);
        Assert.Equal(worth, await NetWorthAsync());
        Assert.Equal(history, await HistoryAsync());

        // 80 units at $125 are the $10,000 that was recorded.
        var entry = await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.AlreadyOwn, Day(2026, 12, 28), 80 * Unit, 8_000_00, 125 * Dollar));
        var after = await NetWorthAsync();
        Assert.Equal(worth.Household, after.Household);
        Assert.Equal(worth.People, after.People);
        Assert.Equal(history, await HistoryAsync());

        // No going back over what is entered, and no value beside it.
        var edit = Edit(await home.AccountAsync(account.Id));
        edit.Source = BalanceSource.Values;
        await home.PutRawAsync($"/prospera/v1/accounts/{account.Id}", edit).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PutRawAsync($"/prospera/v1/accounts/{account.Id}/values", new RecordValueRequest { Date = Day(2026, 12, 28), AmountCents = 1 }).AssertRefusedAsync(StatusCode.FailedPrecondition);

        using (await home.DeleteRawAsync($"/prospera/v1/holdings/entries/{entry.Id}")) { }
        await SwitchAsync(account, BalanceSource.Values);
        Assert.Equal(worth, await NetWorthAsync());
        Assert.Equal(history, await HistoryAsync());
    }

    [Fact]
    public async Task Goals_the_forecast_and_the_account_all_go_by_what_is_held()
    {
        var account = await AddAccountAsync();
        // 10 units for $1,000 in October, now $150 each: worth $1,500.
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 10, 1), 10 * Unit, 1_000_00));
        var security = (await home.GetAsync<ListSecuritiesResponse>("/prospera/v1/securities")).Securities.Single();
        await home.PutAsync<SecurityPrice>($"/prospera/v1/securities/{security.Id}/prices", new RecordPriceRequest { Date = Day(2026, 12, 24), PriceMicros = 150 * Dollar });

        var now = await home.AccountAsync(account.Id);
        Assert.Equal((1_500_00, Day(2026, 12, 24)), (now.BalanceCents, now.ValueDate));
        await home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "House", AccountId = account.Id, TargetCents = 3_000_00 });
        Assert.Equal(1_500_00, (await home.GetAsync<ListGoalProgressResponse>("/prospera/v1/goals:progress")).Goals.Single().NowCents);
        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });
        Assert.Equal(1_500_00, run.Points[0].BalancesCents[run.Accounts.Select(a => a.Id).ToList().IndexOf(account.Id)]);
        // Before the price it was worth what was paid, and before the buy it wasn't there.
        var history = (await HistoryAsync()).Points;
        Assert.Equal([1_000_00, 1_500_00], history.Select(p => p.HouseholdCents).Where(c => c != 0).Distinct());
    }

    [Fact]
    public async Task Each_persons_part_adds_up_to_the_cent_both_ways()
    {
        var account = await AddAccountAsync();
        // Each is worth an odd number of cents, so no half is whole.
        foreach (var code in new[] { "TSAU1", "TSWD1", "KSTR1" }) await AddAsync(Entry(account, code, HoldingEntryKind.AlreadyOwn, Day(2026, 12, 28), Unit, 10_00, 33_330_000));

        var all = await HoldingsAsync();
        Assert.Equal((99_99, 69_99, 0), (all.Total.WorthCents, all.Total.GainCents, all.Total.GainLeavesOut));
        Assert.All(all.Holdings, h => Assert.Equal((33_33, 23_33), (h.Parts.Sum(p => p.WorthCents), h.Parts.Sum(p => p.GainCents))));
        var owners = (await NetWorthAsync()).Accounts.Single(a => a.AccountId == account.Id).Owners;
        foreach (var part in all.People)
        {
            Assert.Equal(part.WorthCents, all.Holdings.SelectMany(h => h.Parts).Where(p => p.PersonId == part.PersonId).Sum(p => p.WorthCents));
            Assert.Equal(part.WorthCents, owners.Single(o => o.PersonId == part.PersonId).AmountCents);
        }
    }

    [Fact]
    public async Task What_cant_be_right_is_refused_and_nothing_is_kept()
    {
        var account = await AddAccountAsync();
        async Task Refused(CreateEntryRequest request, string field)
        {
            var json = await home.PostRawAsync("/prospera/v1/holdings/entries", request).AssertRefusedAsync(StatusCode.InvalidArgument);
            Assert.Contains($"\"{field}\"", json.GetRawText(), StringComparison.Ordinal);
        }

        // Neither a cost nor a price, so there is nothing to say what it is worth.
        var unpriced = Entry(account, "TSAU1", HoldingEntryKind.AlreadyOwn, Day(2026, 12, 1), 10 * Unit, 0);
        await Refused(unpriced, "price_micros");
        Assert.Empty((await home.GetAsync<ListSecuritiesResponse>("/prospera/v1/securities")).Securities);
        await Refused(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 29), Unit, 1_00), "date");
        await Refused(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 1), 0, 1_00), "units_e8");
        await Refused(Entry(account, "TSAU1", HoldingEntryKind.Sell, Day(2026, 12, 1), Unit, 1_00), "units_e8");

        var buy = await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 1), 10 * Unit, 1_000_00));
        await Refused(Entry(account, "tsau1", HoldingEntryKind.Sell, Day(2026, 11, 30), 10 * Unit, 1_100_00), "units_e8");
        await AddAsync(Entry(account, "tsau1", HoldingEntryKind.Sell, Day(2026, 12, 20), 10 * Unit, 1_100_00));
        // The sale would have nothing to sell.
        await home.DeleteRawAsync($"/prospera/v1/holdings/entries/{buy.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.DeleteRawAsync($"/prospera/v1/securities/{buy.SecurityId}").AssertRefusedAsync(StatusCode.FailedPrecondition);

        var change = new UpdateEntryRequest { Id = buy.Id, Version = buy.Version, Date = buy.Date, UnitsE8 = buy.UnitsE8, AmountCents = 900_00 };
        await home.PutAsync<HoldingEntry>($"/prospera/v1/holdings/entries/{buy.Id}", change);
        await home.PutRawAsync($"/prospera/v1/holdings/entries/{buy.Id}", change).AssertRefusedAsync(StatusCode.Aborted);
        var sold = Assert.Single((await HoldingsAsync()).Holdings);
        Assert.Equal((0, 0, 200_00), (sold.UnitsE8, sold.Figures.WorthCents, sold.Figures.GainCents));
    }

    [Fact]
    public async Task An_account_closes_once_nothing_is_held()
    {
        var account = await AddAccountAsync();
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 11, 1), 10 * Unit, 1_000_00));
        await home.PostRawAsync($"/prospera/v1/accounts/{account.Id}:close", new CloseAccountRequest { Version = (await home.AccountAsync(account.Id)).Version }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        var sale = await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Sell, Day(2026, 12, 20), 10 * Unit, 1_100_00));
        await home.CloseAsync(await home.AccountAsync(account.Id));
        await home.DeleteRawAsync($"/prospera/v1/holdings/entries/{sale.Id}").AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Contains((await HistoryAsync()).Points, p => p.HouseholdCents == 1_000_00);
        Assert.Equal(0, (await NetWorthAsync()).Household.NetCents);
    }

    [Fact]
    public async Task Money_put_into_shares_is_in_the_forecast_once()
    {
        // $5,000 of units on Thursday 10 December, paid for from the bank on Saturday 12, and no price since.
        var bank = await home.AddAsync(AccountKind.Transaction, 20_000_00);
        var account = await AddAccountAsync();
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 10), 50 * Unit, 5_000_00));
        var paid = await home.SpendAsync(bank, Day(2026, 12, 12), -5_000_00);
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{paid.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = account.Id });

        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });
        var its = run.Accounts.Single(a => a.Id == account.Id);
        // The day of its price is still told.
        Assert.Equal(Day(2026, 12, 10), its.ValuedOn);
        Assert.Equal(5_000_00, run.Points[0].BalancesCents[run.Accounts.IndexOf(its)]);
        var events = (await home.GetAsync<ListForecastEventsResponse>($"/prospera/v1/forecast/events?years=1&account_id={account.Id}")).Events;
        Assert.DoesNotContain(events, e => e.Label.StartsWith("Transfer with", StringComparison.Ordinal));

        // On the money flow it goes to an account without transactions, and no other side is missing.
        var flow = await home.GetAsync<GetFlowResponse>("/prospera/v1/flow?date.year=2026&date.month=12&date.day=12");
        Assert.Equal((FlowEndKind.ValuedAccount, 5_000_00), flow.Movements.Where(m => m.To.AccountId == account.Id).Select(m => (m.To.Kind, m.AmountCents)).Single());
    }

    [Fact]
    public async Task An_old_dividend_leaves_the_recorded_values_before_the_first_units()
    {
        var account = await AddAccountAsync(BalanceSource.Values);
        await home.RecordAsync(account, Day(2026, 9, 1), 9_000_00);
        await home.RecordAsync(account, Day(2026, 11, 1), 10_000_00);
        account = await SwitchAsync(account, BalanceSource.Holdings);
        var security = (await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.AlreadyOwn, Day(2026, 12, 20), 80 * Unit, 8_000_00, 125 * Dollar))).SecurityId;
        var history = await HistoryAsync();
        Assert.Contains(history.Points, p => p.HouseholdCents == 9_000_00);

        // Paid when nothing here says any units were held.
        var dividend = await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Dividend, Day(2026, 9, 15), 0, 50_00));
        Assert.Equal(history, await HistoryAsync());
        Assert.Equal(50_00, Assert.Single((await HoldingsAsync()).Holdings).Figures.DividendsYearCents);

        // With only the dividend left, its last value stands.
        using (await home.DeleteRawAsync($"/prospera/v1/holdings/entries/{(await EntriesAsync()).Single(e => e.Id != dividend.Id).Id}")) { }
        Assert.Equal(10_000_00, (await home.AccountAsync(account.Id)).BalanceCents);
        Assert.Contains("TSAU1", await browser.GetStringAsync($"/prospera/shares/{account.Id}/{security}", TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_statement_said_stands_when_something_forgotten_is_added_before_it()
    {
        var account = await AddAccountAsync();
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 11, 2), 98 * Unit, 980_00));
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Correction, Day(2026, 12, 20), 100 * Unit, 0));
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Reinvested, Day(2026, 12, 1), 2 * Unit, 20_00));
        Assert.Equal(100 * Unit, Assert.Single((await HoldingsAsync()).Holdings).UnitsE8);
    }

    [Fact]
    public async Task A_gain_that_isnt_known_is_said_to_be_so_in_a_persons_view()
    {
        // Alex's has made $100. Nobody knows what Sam's cost.
        var alexs = home.NewAccount(AccountKind.Shares);
        (alexs.Name, alexs.Source, alexs.OpeningDate) = ("Alex's shares", BalanceSource.Holdings, null);
        await AddAsync(Entry(await home.AddAsync(alexs), "TSAU1", HoldingEntryKind.AlreadyOwn, Day(2026, 12, 28), 10 * Unit, 900_00, 100 * Dollar));
        var sams = alexs.Clone();
        sams.Name = "Sam's shares";
        sams.Owners[0].PersonId = home.Sam.Id;
        await AddAsync(Entry(await home.AddAsync(sams), "TSWD1", HoldingEntryKind.AlreadyOwn, Day(2026, 12, 28), 5 * Unit, 0, 100 * Dollar));

        var people = (await HoldingsAsync()).People;
        Assert.Equal((true, 100_00), (people.Single(p => p.PersonId == home.Alex.Id).HasGainCents, people.Single(p => p.PersonId == home.Alex.Id).GainCents));
        Assert.False(people.Single(p => p.PersonId == home.Sam.Id).HasGainCents);
        var words = Pages.Words(await browser.GetStringAsync($"/prospera/shares?person={home.Sam.Id}", TestContext.Current.CancellationToken));
        var gain = words[words.IndexOf("part, worth now", StringComparison.Ordinal)..words.IndexOf("Dividends, last", StringComparison.Ordinal)];
        Assert.Contains("Cost not known", gain, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_account_with_units_that_are_worth_nothing_doesnt_close()
    {
        var account = await AddAccountAsync();
        var security = (await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 11, 1), 10 * Unit, 1_000_00))).SecurityId;
        await home.PutAsync<SecurityPrice>($"/prospera/v1/securities/{security}/prices", new RecordPriceRequest { Date = Day(2026, 12, 20), PriceMicros = 0, FarIsRight = true });
        async Task<CloseAccountRequest> CloseAsync() => new() { Version = (await home.AccountAsync(account.Id)).Version };
        await home.PostRawAsync($"/prospera/v1/accounts/{account.Id}:close", await CloseAsync()).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Correction, Day(2026, 12, 21), 0, 0));
        await home.CloseAsync(await home.AccountAsync(account.Id));

        // The prices entered can still be read, but not changed.
        var page = $"/prospera/shares/{account.Id}/{security}";
        var holding = await browser.ReadPageAsync(page);
        Assert.Contains($"href=\"{page}/prices\"", holding);
        Assert.DoesNotContain("Enter a price", holding);
        var prices = await browser.ReadPageAsync($"{page}/prices");
        Assert.Contains("20 Dec 2026", prices);
        Assert.DoesNotContain($"{page}/price", prices.Replace($"{page}/prices\"", "", StringComparison.Ordinal));
        using var none = await browser.GetAsync($"{page}/price", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    [Fact]
    public async Task A_security_can_change_its_code_and_keeps_the_old_one()
    {
        var account = await AddAccountAsync();
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 1), Unit, 100_00));
        await AddAsync(Entry(account, "TSWD1", HoldingEntryKind.Buy, Day(2026, 12, 1), Unit, 100_00));
        var security = (await home.GetAsync<ListSecuritiesResponse>("/prospera/v1/securities")).Securities.Single(s => s.Code == "TSAU1");
        var change = new UpdateSecurityRequest { Version = security.Version, Code = "TSWD1", Name = security.Name, Exchange = security.Exchange, Kind = security.Kind };
        await home.PutRawAsync($"/prospera/v1/securities/{security.Id}", change).AssertRefusedAsync(StatusCode.InvalidArgument);
        change.Code = "tsnw1";
        var changed = await home.PutAsync<Security>($"/prospera/v1/securities/{security.Id}", change);
        Assert.Equal(("TSNW1", "TSAU1"), (changed.Code, Assert.Single(changed.PastCodes)));
        change.Version = changed.Version;
        change.Code = "TSAU1";
        Assert.Equal("TSNW1", Assert.Single((await home.PutAsync<Security>($"/prospera/v1/securities/{security.Id}", change)).PastCodes));
    }

    private Task PriceAsync(string securityId, Date date, long micros) =>
        home.PutAsync<SecurityPrice>($"/prospera/v1/securities/{securityId}/prices", new RecordPriceRequest { Date = date, PriceMicros = micros });

    [Fact]
    public async Task A_month_with_a_buy_and_a_dividend_comes_to_what_it_does_by_hand()
    {
        var account = await AddAccountAsync();
        var security = (await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 1, 28), 10 * Unit, 1_000_00))).SecurityId;
        await PriceAsync(security, Day(2026, 11, 28), 120 * Dollar);
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Dividend, Day(2026, 12, 10), 0, 30_00));
        await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 13), 10 * Unit, 1_250_00));
        await PriceAsync(security, Day(2026, 12, 24), 130 * Dollar);
        await PriceAsync(security, Day(2026, 12, 28), 131 * Dollar);

        // 20 at $131 are $2,620. Less $1,200 at the start and $1,250 put in, plus $30 paid out, is $200. At work: $1,200 for 30 days and $1,250
        // for 15 of them, $1,825 on average, and 200 / 1,825 is 10.96%.
        var month = await home.GetAsync<ListHoldingsResponse>("/prospera/v1/holdings?period=HOLDING_PERIOD_ONE_MONTH");
        Assert.Equal((Day(2026, 11, 28), 2_620_00, 200_00, 1096, false), (month.From, month.Total.WorthCents, month.Total.GainCents, month.Total.ReturnBp, month.Total.HasYearlyBp));
        Assert.Equal(30_00, month.Total.DividendsYearCents);
        // A dollar more on 20 units that were worth $2,600.
        Assert.Equal(new DayChange { Date = Day(2026, 12, 28), Since = Day(2026, 12, 24), ChangeCents = 20_00, ChangeBp = 77 }, month.Total.DayChange);

        // For all time: $370 on what is held, nothing sold, and $30.
        var one = await home.GetAsync<GetHoldingResponse>($"/prospera/v1/holdings/{account.Id}/{security}");
        Assert.Equal((400_00, 370_00, 0, 30_00), (one.Holding.Figures.GainCents, one.HeldGainCents, one.SoldGainCents, one.DividendsCents));
        Assert.Equal(new DividendYear { Ending = 2027, CashCents = 30_00 }, Assert.Single(one.Years));

        var history = await home.GetAsync<GetHoldingHistoryResponse>($"/prospera/v1/holdings/history?period=HOLDING_PERIOD_ONE_MONTH&security_id={security}");
        Assert.Equal(31, history.Points.Count);
        Assert.Equal((1_200_00, 1_200_00, 120 * Dollar), (history.Points[0].WorthCents, history.Points[0].PutInCents, history.Points[0].PriceMicros));
        Assert.Equal((2_620_00, 2_420_00), (history.Points[^1].WorthCents, history.Points[^1].PutInCents));

        var overview = Pages.Words(await browser.GetStringAsync("/prospera/net-worth", TestContext.Current.CancellationToken));
        Assert.Contains("Tsau1".ToUpperInvariant(), overview, StringComparison.Ordinal);
        foreach (var period in ShareText.Periods) Assert.Contains("$2,620.00", await browser.GetStringAsync($"/prospera/shares?period={period.Slug}", TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("Where the gain came from", await browser.GetStringAsync($"/prospera/shares/{account.Id}/{security}", TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_split_a_transfer_and_a_correction_gain_and_lose_nothing()
    {
        var (from, to) = (await AddAccountAsync(), await AddAccountAsync(name: "Other shares"));
        var security = (await AddAsync(Entry(from, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 1), 10 * Unit, 1_000_00))).SecurityId;
        var split = new RecordSplitRequest { Date = Day(2026, 12, 10), NewUnits = 2, OldUnits = 1 };
        await home.PostAsync<SecuritySplit>($"/prospera/v1/securities/{security}/splits", split);
        await home.PostRawAsync($"/prospera/v1/securities/{security}/splits", split).AssertRefusedAsync(StatusCode.InvalidArgument);
        var holding = Assert.Single((await HoldingsAsync()).Holdings);
        Assert.Equal((20 * Unit, 50 * Dollar, 1_000_00, 0), (holding.UnitsE8, holding.Price.PriceMicros, holding.Figures.WorthCents, holding.Figures.GainCents));

        // A quarter goes, with a quarter of the cost.
        var move = Entry(from, "TSAU1", HoldingEntryKind.TransferOut, Day(2026, 12, 15), 5 * Unit, 0);
        move.OtherAccountId = to.Id;
        await AddAsync(move);
        var both = await HoldingsAsync();
        Assert.Equal([(15 * Unit, 750_00L), (5 * Unit, 250_00L)], both.Holdings.Select(h => (h.UnitsE8, h.CostCents)));
        Assert.Equal((1_000_00, 0), (both.Total.WorthCents, both.Total.GainCents));
        // Both accounts tell of it.
        Assert.Equal(2, (await home.GetAsync<ListEntriesResponse>($"/prospera/v1/holdings/entries?account_id={from.Id}")).Entries.Count);
        Assert.Equal(5 * Unit, Assert.Single((await home.GetAsync<ListEntriesResponse>($"/prospera/v1/holdings/entries?account_id={to.Id}")).Entries).HeldE8);

        var correction = await AddAsync(Entry(from, "TSAU1", HoldingEntryKind.Correction, Day(2026, 12, 20), 15 * Unit + 1000, 0));
        Assert.Equal((15 * Unit + 1000, 1000, 15 * Unit + 1000), (correction.UnitsE8, correction.CorrectedByE8, correction.HeldE8));
        // There were none before the buy, so there is nothing to correct then.
        await home.PostRawAsync("/prospera/v1/holdings/entries", Entry(from, "TSAU1", HoldingEntryKind.Correction, Day(2026, 11, 30), Unit, 0)).AssertRefusedAsync(StatusCode.InvalidArgument);

        await PriceAsync(security, Day(2026, 12, 28), 60 * Dollar);
        Assert.Contains("2 for 1", await browser.GetStringAsync($"/prospera/shares/{from.Id}/{security}", TestContext.Current.CancellationToken), StringComparison.Ordinal);
        using var removed = await browser.SendFormAsync($"/prospera/shares/{from.Id}/{security}", $"/prospera/shares/{from.Id}/{security}/splits/2026-12-10/delete");
        Assert.Equal(HttpStatusCode.Found, removed.StatusCode);
        // Without it there would be 5 and 5, but the statement said what there were in the first.
        Assert.Equal([15 * Unit + 1000, 5 * Unit], (await HoldingsAsync()).Holdings.Select(h => h.UnitsE8));
    }

    [Fact]
    public async Task Every_kind_can_be_entered_on_its_page_and_opens_with_what_was_typed()
    {
        var account = await AddAccountAsync();
        var security = (await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 1), 10 * Unit, 1_000_00))).SecurityId;
        foreach (var (slug, fields) in new (string, (string, string)[])[]
        {
            ("dividend", [("amount_cents", "10.50"), ("franking_credit_cents", "4.50")]),
            ("reinvested", [("amount_cents", "100"), ("units_e8", "1"), ("carried_forward_cents", "0.40")]),
            ("transfer-in", [("units_e8", "2"), ("amount_cents", "150"), ("cost_exact", "true")]),
            ("transfer-out", [("units_e8", "3"), ("other_account_id", "")]),
            ("correction", [("units_e8", "10.25")]),
        })
        {
            using var saved = await browser.SendFormAsync($"/prospera/shares/add?kind={slug}", $"/prospera/shares/add/{slug}", [("security_id", security), ("date", "2026-12-28"), .. fields]);
            Assert.True(saved.StatusCode == HttpStatusCode.Found, slug + ": " + Pages.Words(await saved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
        }

        var page = $"/prospera/shares/{account.Id}/{security}";
        var entries = (await home.GetAsync<ListEntriesResponse>("/prospera/v1/holdings/entries")).Entries;
        Assert.Equal(6, entries.Count);
        var correction = entries.Single(e => e.Kind == HoldingEntryKind.Correction);
        Assert.Equal((25_000_000, 10 * Unit + 25_000_000), (correction.CorrectedByE8, correction.UnitsE8));
        Assert.Contains("value=\"10.25\"", await browser.GetStringAsync($"{page}/entries/{correction.Id}/edit", TestContext.Current.CancellationToken), StringComparison.Ordinal);
        var dividend = entries.Single(e => e.Kind == HoldingEntryKind.Dividend);
        Assert.Contains("value=\"4.50\"", await browser.GetStringAsync($"{page}/entries/{dividend.Id}/edit", TestContext.Current.CancellationToken), StringComparison.Ordinal);
        // An older address of the form leads to it.
        using var older = await browser.GetAsync($"{page}?edit={dividend.Id}", TestContext.Current.CancellationToken);
        Assert.Equal($"{page}/entries/{dividend.Id}/edit", new Uri(new Uri("http://localhost"), older.Headers.Location!).PathAndQuery);
        using var edited = await browser.SendFormAsync($"{page}/entries/{dividend.Id}/edit", $"{page}/entries/{dividend.Id}/edit", ("date", "2026-12-28"), ("amount_cents", "11"));
        Assert.Equal(HttpStatusCode.Found, edited.StatusCode);
        Assert.Contains("a dividend of TSAU1 in Index funds", Pages.Words(await browser.GetStringAsync("/prospera/changes", TestContext.Current.CancellationToken)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_price_far_from_the_last_one_is_saved_only_when_it_is_said_to_be_right()
    {
        var account = await AddAccountAsync();
        var security = (await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 1), 10 * Unit, 1_000_00))).SecurityId;
        async Task<int> CountAsync() => (await home.GetAsync<ListPricesResponse>($"/prospera/v1/securities/{security}/prices")).Prices.Count;
        var slip = new RecordPriceRequest { SecurityId = security, Date = Day(2026, 12, 24), PriceMicros = 10_100_000 };
        await home.PutRawAsync($"/prospera/v1/securities/{security}/prices", slip).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PostRawAsync("/prospera/v1/securities/prices:record", new RecordPricesRequest { Prices = { slip } }).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PostRawAsync("/prospera/v1/holdings/entries", Entry(account, "TSAU1", HoldingEntryKind.TransferIn, Day(2026, 12, 24), Unit, 0, 10_100_000)).AssertRefusedAsync(StatusCode.InvalidArgument);
        var check = Assert.Single((await home.PostAsync<CheckPricesResponse>("/prospera/v1/securities/prices:check", new CheckPricesRequest { Prices = { slip } })).Checks);
        Assert.Equal((true, Day(2026, 12, 1), 100 * Dollar), (check.IsFar, check.Last.Date, check.Last.PriceMicros));

        // Each page says so beside it, with the last price, and saves it once ticked.
        var page = $"/prospera/shares/{account.Id}/{security}";
        const string tick = "name=\"far_is_right\"";
        foreach (var (address, action, price) in new[] { (page, page + "/price", "price_micros"), ("/prospera/shares/prices", "/prospera/shares/prices/record", ShareForms.PriceName(security)) })
        {
            Assert.DoesNotContain(tick, await browser.GetStringAsync(address, TestContext.Current.CancellationToken), StringComparison.Ordinal);
            using var refused = await browser.SendFormAsync(address, action, ("date", "2026-12-24"), (price, "10.10"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            var html = await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains(tick, html, StringComparison.Ordinal);
            Assert.Contains("Old: $100.00 on 1 Dec 2026, from your own trade", Pages.Words(html), StringComparison.Ordinal);
            Assert.Equal(0, await CountAsync());
        }

        using var pasted = await browser.SendFormAsync("/prospera/shares/prices/paste", "/prospera/shares/prices/preview", ("lines", "TSAU1,24/12/2026,10.10"));
        var shown = await pasted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Far from the last price Last: $100.00 on 1 Dec", Pages.Words(shown), StringComparison.Ordinal);
        using var unticked = await browser.SendAsync(Pages.FormRequest(shown, "/prospera/shares/prices/paste"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unticked.StatusCode);
        Assert.Equal(0, await CountAsync());

        // With a 10 for 1 split between them it isn't far, and nothing need be said.
        await home.PostAsync<SecuritySplit>($"/prospera/v1/securities/{security}/splits", new RecordSplitRequest { Date = Day(2026, 12, 20), NewUnits = 10, OldUnits = 1 });
        using var fine = await browser.SendFormAsync("/prospera/shares/prices", "/prospera/shares/prices/record", ("date", "2026-12-24"), (ShareForms.PriceName(security), "10.10"));
        Assert.Equal(HttpStatusCode.Found, fine.StatusCode);
        using var ticked = await browser.SendFormAsync(page, page + "/price", ("date", "2026-12-28"), ("price_micros", "30"), ("far_is_right", "true"));
        Assert.Equal(HttpStatusCode.Found, ticked.StatusCode);
        Assert.Equal(2, await CountAsync());
    }

    [Fact]
    public async Task Pasted_prices_are_shown_first_and_saved_as_shown()
    {
        var account = await AddAccountAsync();
        var security = (await AddAsync(Entry(account, "TSAU1", HoldingEntryKind.Buy, Day(2026, 12, 1), 10 * Unit, 1_000_00))).SecurityId;
        const string lines = "Code,Date,Price\nTSAU1,23/12/2026,101.5\ntsau1,102.25\nNOPE,1\n";
        using var preview = await browser.SendFormAsync("/prospera/shares/prices/paste", "/prospera/shares/prices/preview", ("lines", lines));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var html = await preview.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("2 prices will be saved. 2 lines will be left out.", Pages.Words(html), StringComparison.Ordinal);
        Assert.Empty((await home.GetAsync<ListPricesResponse>($"/prospera/v1/securities/{security}/prices")).Prices);

        // A browser reads the page's marks for new lines.
        var save = Pages.FormRequest(html.Replace("&#xA;", "\n", StringComparison.Ordinal), "/prospera/shares/prices/paste");
        using var saved = await browser.SendFormAsync("/prospera/shares/prices/paste", "/prospera/shares/prices/preview", ("lines", "TSAU1 1"));
        Assert.Contains("No line could be read as a price.", Pages.Words(await saved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)), StringComparison.Ordinal);
        using var done = await browser.SendAsync(save, TestContext.Current.CancellationToken);
        Assert.Equal("/prospera/shares", done.Headers.Location?.OriginalString);
        Assert.Equal([102_250_000L, 101_500_000L], (await home.GetAsync<ListPricesResponse>($"/prospera/v1/securities/{security}/prices")).Prices.Select(p => p.PriceMicros));
    }

    [Fact]
    public async Task A_person_can_change_over_enter_a_holding_and_correct_it_on_the_pages()
    {
        var account = await AddAccountAsync(BalanceSource.Values);
        await home.RecordAsync(account, Day(2026, 12, 20), 10_000_00);
        using var over = await browser.SendFormAsync($"/prospera/accounts/{account.Id}", $"/prospera/accounts/{account.Id}/holdings");
        Assert.Equal(HttpStatusCode.Found, over.StatusCode);
        Assert.Equal($"/prospera/shares/add?kind=already-own&account={account.Id}", over.Headers.Location?.OriginalString);

        const string add = "/prospera/shares/add?kind=already-own";
        (string, string)[] typed = [("date", "2026-12-28"), ("code", "TSAU1"), ("name", "Tallow Street"), ("exchange", "Asx"), ("security_kind", "Etf")];
        using var wrong = await browser.SendFormAsync(add, "/prospera/shares/add/already-own", [.. typed, ("units_e8", "eighty"), ("amount_cents", "8000")]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        using var right = await browser.SendFormAsync(add, "/prospera/shares/add/already-own", [.. typed, ("units_e8", "80.5"), ("amount_cents", "8,000"), ("price_micros", "$125.10")]);
        Assert.Equal(HttpStatusCode.Found, right.StatusCode);
        var page = right.Headers.Location!.OriginalString;

        // 80.5 at $125.10 is $10,070.55.
        var html = await browser.GetStringAsync(page, TestContext.Current.CancellationToken);
        Assert.Contains("$10,070.55", html, StringComparison.Ordinal);
        Assert.Contains("an estimate", html, StringComparison.Ordinal);
        var shares = await browser.ReadPageAsync("/prospera/shares");
        Assert.Contains("TSAU1", shares);
        Assert.Contains("Dividends in 12 months", shares);
        Assert.Contains("class=\"owner", shares);

        var entry = Assert.Single((await home.GetAsync<ListEntriesResponse>("/prospera/v1/holdings/entries")).Entries);
        using var edited = await browser.SendFormAsync($"{page}/entries/{entry.Id}/edit", $"{page}/entries/{entry.Id}/edit", ("date", "2026-12-28"), ("units_e8", "80"), ("amount_cents", "8000"));
        Assert.Equal(HttpStatusCode.Found, edited.StatusCode);
        using var prices = await browser.SendFormAsync("/prospera/shares/prices", "/prospera/shares/prices/record", ("date", "2026-12-28"), (ShareForms.PriceName(entry.SecurityId), "130"));
        Assert.Equal(HttpStatusCode.Found, prices.StatusCode);
        Assert.Equal(10_400_00, (await home.AccountAsync(account.Id)).BalanceCents);

        using var gone = await browser.SendFormAsync(page, $"{page}/entries/{entry.Id}/delete");
        Assert.Equal("/prospera/shares", gone.Headers.Location?.OriginalString);
        Assert.Contains("Go back to recording its value", await browser.GetStringAsync($"/prospera/accounts/{account.Id}", TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }
}
