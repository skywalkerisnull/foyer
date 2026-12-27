using System.Text.Json;
using Google.Type;
using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using AccountTerms = Prospera.Contracts.V1.AccountTerms;
using AssumptionKey = Prospera.Contracts.V1.AssumptionKey;
using Frequency = Prospera.Contracts.V1.Frequency;
using Indexation = Prospera.Contracts.V1.Indexation;
using LoanTerms = Prospera.Contracts.V1.LoanTerms;
using RateScope = Prospera.Contracts.V1.RateScope;
using RateStep = Prospera.Contracts.V1.RateStep;
using RepaymentType = Prospera.Contracts.V1.RepaymentType;

namespace Prospera.IntegrationTests;

/// <summary>Scenarios, each test on its own database because a run is of everything in it.</summary>
[Collection(ProsperaCollection.Name)]
public class ScenarioApiTests(ProsperaFixture fixture)
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] WrongFields(JsonElement refusal) =>
        [.. refusal.GetProperty("details")[0].GetProperty("fieldViolations").EnumerateArray().Select(v => v.GetProperty("field").GetString()!)];

    /// <summary>A home with an everyday account, a loan with terms, shares that grow at a rate of their own, a pay and a bill.</summary>
    private sealed class Scene : IAsyncDisposable
    {
        public required ProsperaFactory Host { get; init; }
        public required Household Home { get; init; }
        public required ProsperaApiClient Api { get; init; }
        public required Account Everyday { get; init; }
        public required Account Loan { get; init; }
        public required Account Shares { get; init; }
        public required RecurringItem Pay { get; init; }
        public required RecurringItem Bill { get; init; }

        public static async Task<Scene> CreateAsync(ProsperaFixture fixture)
        {
            var host = fixture.OnNewDatabase(Today);
            var home = await Household.CreateAsync(fixture, host);
            var everyday = await home.AddAsync(home.NewJointAccount(opening: 20_000_000));
            var asked = home.NewAccount(AccountKind.Mortgage, -50_000_000);
            (asked.Name, asked.Source) = ("Home loan", BalanceSource.Transactions);
            var loan = await home.AddAsync(asked);
            await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{loan.Id}/terms", new SetAccountTermsRequest
            {
                Loan = new LoanTerms
                {
                    Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1),
                    RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id, ChargeDay = 1,
                },
            });
            var shares = await home.AddAsync(AccountKind.Shares);
            await home.RecordAsync(shares, Day(2026, 12, 1), 1_000_000);
            await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{shares.Id}/terms", new SetAccountTermsRequest { Growth = new() { YearlyRateBp = 700 } });
            var pay = await ItemAsync(home, everyday, RecurringKind.Income, 600_000, "Salary", home.Alex);
            await home.PutAsync<PayDetail>($"/prospera/v1/recurring/{pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 9_600_000, NetPerPayCents = 600_000 });
            return new()
            {
                Host = host, Home = home, Api = new(home.Client), Everyday = everyday, Loan = loan, Shares = shares, Pay = pay,
                Bill = await ItemAsync(home, everyday, RecurringKind.Bill, -10_000, "Internet"),
            };
        }

        private static async Task<RecurringItem> ItemAsync(Household home, Account account, RecurringKind kind, long cents, string name, Person? person = null) =>
            await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = name, Kind = kind, AccountId = account.Id, PersonId = person?.Id ?? "", AmountCents = cents, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 10), MatchText = name,
                CategoryId = (await home.AddCategoryAsync(kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending)).Id,
            });

        public async Task<Scenario> ScenarioAsync(string name, params ScenarioChange[] changes)
        {
            var scenario = await Api.CreateScenarioAsync(new() { Name = name }, Ct);
            foreach (var change in changes) scenario = await Api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = change }, Ct);
            return scenario;
        }

        public Task<RunForecastResponse> RunAsync(params Scenario[] scenarios) => Api.RunForecastAsync(new() { Years = 1, ScenarioIds = { scenarios.Select(s => s.Id) } }, Ct);

        public long OnDay(RunForecastResponse run, string account, Date day) =>
            run.Points.Single(p => p.Date.Equals(day)).BalancesCents[run.Accounts.Select(a => a.Id).ToList().IndexOf(account)];

        public async ValueTask DisposeAsync()
        {
            Home.Dispose();
            await Host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Every_change_kind_round_trips()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var (everyday, loan) = (scene.Everyday.Id, scene.Loan.Id);
        var super = await scene.Home.AddAsync(AccountKind.Super);
        await scene.Home.RecordAsync(super, Day(2026, 12, 1), 5_000_000);
        AccountOwner[] both = [new() { PersonId = scene.Home.Alex.Id, BasisPoints = 6000 }, new() { PersonId = scene.Home.Sam.Id, BasisPoints = 4000 }];
        ScenarioChange[] all =
        [
            new() { SetRate = new() { AccountId = loan, From = Day(2027, 3, 1), RateBp = 575 } },
            new() { ShiftRates = new() { Scope = RateScope.Both, From = Day(2027, 4, 1), DeltaBp = -25 } },
            new() { SetRepayment = new() { LoanId = loan, From = Day(2027, 5, 1), RepaymentCents = 400_000, Frequency = Frequency.Fortnightly } },
            new() { SetRepaymentType = new() { LoanId = loan, From = Day(2027, 6, 1), RepaymentType = RepaymentType.InterestOnly, InterestOnlyUntil = Day(2029, 6, 1) } },
            new() { Refinance = new() { LoanId = loan, On = Day(2027, 7, 1), RateBp = 550, TermEnds = Day(2050, 1, 1), CostsCents = 50_000, CostsFromAccountId = everyday } },
            new() { OneOff = new() { On = Day(2027, 2, 1), FromAccountId = everyday, ToAccountId = loan, AmountCents = 100_000, Name = "Bonus to the loan" } },
            new() { AddFlow = new() { Name = "Gym", Kind = RecurringKind.Bill, AccountId = everyday, AmountCents = 2_000, Frequency = Frequency.Weekly, First = Day(2027, 1, 4), Last = Day(2028, 1, 4), Indexation = Indexation.Own, OwnRateBp = 400 } },
            new() { ChangeFlow = new() { FlowId = scene.Bill.Id, From = Day(2027, 3, 1), AmountCents = 0 } },
            new() { EndFlow = new() { FlowId = scene.Bill.Id, On = Day(2027, 9, 1) } },
            new() { ChangeSpending = new() { From = Day(2027, 3, 1), To = Day(2027, 5, 31), PercentBp = 9000 } },
            new() { ChangePay = new() { PayId = scene.Pay.Id, From = Day(2027, 3, 1), To = Day(2027, 5, 31), PercentBp = 0 } },
            new() { AddPay = new() { Name = "Second job", PersonId = scene.Home.Sam.Id, AccountId = everyday, GrossYearlyCents = 3_000_000, Frequency = Frequency.Fortnightly, First = Day(2027, 2, 5), NetPerPayCents = 100_000, SacrificePerPayCents = 5_000, SuperAccountId = super.Id } },
            new() { BuyCar = new() { On = Day(2027, 4, 1), Name = "Wagon", PriceCents = 4_000_000, DepositCents = 1_000_000, DepositFromAccountId = everyday, RateBp = 750, Months = 60, Frequency = Frequency.Monthly, PaidFromAccountId = everyday, DepreciationBp = 1500, Owners = { both } } },
            new() { BuyProperty = new() { On = Day(2027, 8, 1), Name = "Unit", PriceCents = 60_000_000, DepositCents = 12_000_000, DepositFromAccountId = everyday, CostsCents = 2_500_000, RateBp = 640, Years = 30, RepaymentType = RepaymentType.InterestOnly, InterestOnlyYears = 5, PaidFromAccountId = everyday, Owners = { both }, GrowthBp = 300, YearlyCostsCents = 600_000, Investment = true, WeeklyRentCents = 55_000, CapitalWorksYearlyCents = 700_000, NewBuild = true } },
            new() { SetAssumption = new() { Assumption = AssumptionKey.VehicleGrowth, ValueBp = -1000 } },
        ];
        Assert.Equal(Enum.GetValues<ScenarioChange.ChangeOneofCase>().Except([ScenarioChange.ChangeOneofCase.None]).Order(), all.Select(c => c.ChangeCase).Order());
        // Spending needs something to change.
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 20), -10_000);

        var scenario = await scene.ScenarioAsync("Everything", all);

        Assert.Equal(scenario, await scene.Api.GetScenarioAsync(scenario.Id, Ct));
        Assert.Equal([scenario], await scene.Api.ListScenariosAsync(Ct));
        Assert.Equal(all, scenario.Changes.Select(Bare));
        Assert.Equal(
            [
                "Set the rate of Home loan", "Cut loan and savings rates", "Set the repayment of Home loan", "Make Home loan interest only", "Refinance Home loan", "One-off: Bonus to the loan", "Add Gym",
                "Change Internet", "End Internet", "Change all spending", "Change Salary", "Add Second job", "Buy Wagon", "Buy Unit", "Assume another loss in value of vehicles",
            ], scenario.Changes.Select(c => c.Summary));
        Assert.Empty((await scene.RunAsync(scenario)).LeftOut);

        // Each can be saved again as it is, and that records nothing.
        var records = (await scene.Home.ChangesAsync(scenario.Id)).Count;
        foreach (var change in scenario.Changes) scenario = await scene.Api.UpdateChangeAsync(new() { ScenarioId = scenario.Id, Id = change.Id, Change = change }, Ct);
        Assert.Equal(all, scenario.Changes.Select(Bare));
        Assert.Equal(records, (await scene.Home.ChangesAsync(scenario.Id)).Count);

        static ScenarioChange Bare(ScenarioChange change)
        {
            var bare = change.Clone();
            (bare.Id, bare.Summary, bare.Version) = ("", "", 0);
            return bare;
        }
    }

    [Fact]
    public async Task A_scenario_changes_the_forecast()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var end = Day(2027, 1, 31);
        var before = await scene.RunAsync();
        var scenario = await scene.ScenarioAsync("Holiday", new ScenarioChange { OneOff = new() { On = Day(2027, 1, 20), FromAccountId = scene.Everyday.Id, AmountCents = 350_000, Name = "Flights" } });

        var after = await scene.RunAsync(scenario);

        Assert.Equal(scene.OnDay(before, scene.Everyday.Id, end) - 350_000, scene.OnDay(after, scene.Everyday.Id, end));
        var events = await scene.Api.ListForecastEventsAsync(new() { Years = 1, ScenarioIds = { scenario.Id }, From = Day(2027, 1, 20), To = Day(2027, 1, 20) }, Ct);
        var flights = Assert.Single(events.Events, e => e.Label == "Flights");
        Assert.Equal((-350_000, scenario.Changes[0].Id), (flights.AmountCents, flights.ChangeId));
        Assert.Equal(before, await scene.RunAsync());
    }

    [Fact]
    public async Task Change_to_a_deleted_item_is_left_out_and_named()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Cancel", new ScenarioChange { EndFlow = new() { FlowId = scene.Bill.Id, On = Day(2027, 3, 1) } });
        await scene.Home.DeleteRawAsync($"/prospera/v1/recurring/{scene.Bill.Id}");

        var run = await scene.RunAsync(scenario);

        var left = Assert.Single(run.LeftOut);
        Assert.Equal((scenario.Id, scenario.Changes[0].Id, "End Internet"), (left.ScenarioId, left.ChangeId, left.Summary));
        Assert.NotEmpty(left.Reason);
        Assert.Equal((await scene.RunAsync()).Points, run.Points);
    }

    [Fact]
    public async Task Renaming_an_account_does_not_break_a_scenario()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Lower", new ScenarioChange { SetRate = new() { AccountId = scene.Loan.Id, From = Day(2027, 1, 5), RateBp = 500 } });
        var points = (await scene.RunAsync(scenario)).Points;
        var edit = Edit(await scene.Home.AccountAsync(scene.Loan.Id));
        edit.Name = "Mortgage";
        await scene.Home.PutAsync<Account>($"/prospera/v1/accounts/{scene.Loan.Id}", edit);

        var run = await scene.RunAsync(scenario);

        Assert.Empty(run.LeftOut);
        Assert.Equal(points, run.Points);
        Assert.Equal("Set the rate of Mortgage", (await scene.Api.GetScenarioAsync(scenario.Id, Ct)).Changes[0].Summary);
    }

    [Fact]
    public async Task Compare_baseline_only_equals_RunForecast()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var cheaper = await scene.ScenarioAsync("Cheaper", new ScenarioChange { SetRate = new() { AccountId = scene.Loan.Id, From = Day(2026, 12, 28), RateBp = 0 } });

        var alone = await scene.Api.CompareScenariosAsync(new() { Years = 1 }, Ct);
        var compared = await scene.Api.CompareScenariosAsync(new() { Years = 1, Combinations = { new Combination(), new Combination { ScenarioIds = { cheaper.Id } } } }, Ct);

        var run = await scene.RunAsync();
        Assert.Equal(run, alone.Baseline.Forecast);
        Assert.Empty(alone.Combinations);
        Assert.Equal(alone.Baseline, compared.Baseline);
        Assert.Equal(alone.Baseline, compared.Combinations[0]);
        Assert.Equal((run.Points[^1].NetWorthCents, 0), (alone.Baseline.Summary.EndNetWorthCents, alone.Baseline.Summary.NetWorthDifferenceCents));
        Assert.Equal(run.Points.Sum(p => p.InterestChargedCents), alone.Baseline.Summary.InterestChargedCents);
        var other = compared.Combinations[1];
        Assert.Equal(await scene.RunAsync(cheaper), other.Forecast);
        Assert.Equal(other.Summary.EndNetWorthCents - run.Points[^1].NetWorthCents, other.Summary.NetWorthDifferenceCents);
        Assert.True(other.Summary.NetWorthDifferenceCents > 0);
        Assert.Equal((scene.Loan.Id, null), (Assert.Single(other.Summary.Debts).AccountId, other.Summary.Debts[0].ClearedOn));
    }

    [Fact]
    public async Task Combination_order_is_respected()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var (day, on) = (Day(2027, 1, 10), Day(2027, 1, 31));
        ScenarioChange To(long cents) => new() { ChangeFlow = new() { FlowId = scene.Bill.Id, From = day, AmountCents = cents } };
        var (one, two) = (await scene.ScenarioAsync("One", To(20_000)), await scene.ScenarioAsync("Two", To(30_000)));

        var (first, second) = (await scene.RunAsync(one, two), await scene.RunAsync(two, one));

        // The last one wins: 30,000 is 10,000 more than 20,000.
        Assert.Equal(10_000, scene.OnDay(second, scene.Everyday.Id, on) - scene.OnDay(first, scene.Everyday.Id, on));

        // Within a scenario the same goes for its changes.
        var both = await scene.ScenarioAsync("Both", To(20_000), To(30_000));
        Assert.Equal(first.Points, (await scene.RunAsync(both)).Points);
        both = await scene.Api.MoveChangeAsync(new() { ScenarioId = both.Id, Id = both.Changes[1].Id, Position = 1 }, Ct);
        Assert.Equal([30_000, 20_000], both.Changes.Select(c => c.ChangeFlow.AmountCents));
        Assert.Equal(second.Points, (await scene.RunAsync(both)).Points);
        both = await scene.Api.RemoveChangeAsync(both.Id, both.Changes[1].Id, Ct);
        Assert.Equal(first.Points, (await scene.RunAsync(both)).Points);
    }

    [Fact]
    public async Task Up_to_three_combinations()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Any");
        var three = new CompareScenariosRequest { Years = 1, Combinations = { new Combination(), new Combination(), new Combination { ScenarioIds = { scenario.Id } } } };
        Assert.Equal(3, (await scene.Api.CompareScenariosAsync(three, Ct)).Combinations.Count);

        three.Combinations.Add(new Combination());
        CompareScenariosRequest[] wrong =
        [
            three, new() { Years = 1, Combinations = { new Combination { ScenarioIds = { scenario.Id, scenario.Id } } } }, new() { Years = 1, Combinations = { new Combination { ScenarioIds = { Guid.NewGuid().ToString() } } } },
        ];
        foreach (var request in wrong) Assert.Equal(["combinations"], WrongFields(await scene.Home.PostRawAsync("/prospera/v1/scenarios:compare", request).AssertRefusedAsync(StatusCode.InvalidArgument)));
        await scene.Home.PostRawAsync("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1, ScenarioIds = { scenario.Id, scenario.Id } }).AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task Scenario_changes_are_recorded()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Move", new ScenarioChange { SetRate = new() { AccountId = scene.Loan.Id, From = Day(2027, 1, 5), RateBp = 500 } });
        var change = scenario.Changes[0].Clone();
        change.SetRate.RateBp = 525;
        await scene.Api.UpdateChangeAsync(new() { ScenarioId = scenario.Id, Id = change.Id, Change = change }, Ct);
        await scene.Api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = new() { EndFlow = new() { FlowId = scene.Bill.Id, On = Day(2027, 3, 1) } } }, Ct);
        await scene.Api.MoveChangeAsync(new() { ScenarioId = scenario.Id, Id = change.Id, Position = 9 }, Ct);
        await scene.Api.RemoveChangeAsync(scenario.Id, change.Id, Ct);
        await scene.Api.UpdateScenarioAsync(new() { Id = scenario.Id, Version = scenario.Version, Name = "Stay", Note = "For now" }, Ct);
        var copy = await scene.Api.CopyScenarioAsync(new() { Id = scenario.Id }, Ct);
        await scene.Api.DeleteScenarioAsync(scenario.Id, Ct);

        var records = await scene.Home.ChangesAsync(scenario.Id);

        Assert.All(records, r => Assert.Equal(("scenario", scene.Home.Alex.Id), (r.RecordType, r.PersonId)));
        Assert.Equal(["deleted", "changed", "change_removed", "change_moved", "change_added", "change_changed", "change_added", "created"], records.Select(r => r.Action));
        Assert.Equal(
            [
                "deleted the what-if Stay", "changed the what-if Move", "removed \u201cSet the rate of Home loan\u201d from the what-if Move", "moved \u201cSet the rate of Home loan\u201d in the what-if Move from place 1 to place 2",
                "added \u201cEnd Internet\u201d to the what-if Move", "changed \u201cSet the rate of Home loan\u201d in the what-if Move", "added \u201cSet the rate of Home loan\u201d to the what-if Move", "added the what-if Move",
            ], records.Select(r => ChangeText.Describe(r, new Dictionary<string, string>()).Text));
        Assert.Equal([new ChangeLine("Interest rate", "5%", "5.25%")], ChangeText.Describe(records[5], new Dictionary<string, string>()).Lines);
        Assert.Equal("copied the what-if Stay as Copy of Stay", ChangeText.Describe(Assert.Single(await scene.Home.ChangesAsync(copy.Id)), new Dictionary<string, string>()).Text);
    }

    [Fact]
    public async Task A_copy_names_what_its_own_changes_add()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Car", new ScenarioChange
        {
            BuyCar = new()
            {
                On = Day(2027, 2, 1), Name = "Wagon", PriceCents = 4_000_000, DepositCents = 1_000_000, DepositFromAccountId = scene.Everyday.Id, RateBp = 750, Months = 60, Frequency = Frequency.Monthly,
                PaidFromAccountId = scene.Everyday.Id, DepreciationBp = 1500, Owners = { new AccountOwner { PersonId = scene.Home.Alex.Id, BasisPoints = 10000 } },
            },
        });
        var bought = (await scene.RunAsync(scenario)).Accounts.Where(a => a.ChangeId.Length > 0).ToDictionary(a => a.Kind);
        Assert.Equal([AccountKind.CarLoan, AccountKind.Vehicle], bought.Keys.Order());
        var carLoan = bought[AccountKind.CarLoan].Id;
        scenario = await scene.Api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = new() { SetRepayment = new() { LoanId = carLoan, From = Day(2027, 6, 1), RepaymentCents = 100_000 } } }, Ct);
        Assert.Equal("Set the repayment of Wagon loan", scenario.Changes[1].Summary);

        var copy = await scene.Api.CopyScenarioAsync(new() { Id = scenario.Id, Name = "Car again" }, Ct);
        await scene.Api.DeleteScenarioAsync(scenario.Id, Ct);

        var run = await scene.RunAsync(copy);
        Assert.Empty(run.LeftOut);
        Assert.NotEqual(carLoan, copy.Changes[1].SetRepayment.LoanId);
        Assert.Contains(run.Accounts, a => a.Id == copy.Changes[1].SetRepayment.LoanId && a.Kind == AccountKind.CarLoan);
        await scene.Home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/scenarios/{scenario.Id}").AssertRefusedAsync(StatusCode.NotFound);

        // Two purchases of the same name are still two, and the loan of one that is removed is gone.
        copy = await scene.Api.RemoveChangeAsync(copy.Id, copy.Changes[0].Id, Ct);
        Assert.Equal("Set the repayment of Wagon loan", Assert.Single((await scene.RunAsync(copy)).LeftOut).Summary);
    }

    [Fact]
    public async Task An_assumption_says_which_rates_it_replaced()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Slump",
            new ScenarioChange { SetAssumption = new() { Assumption = AssumptionKey.SharesGrowth, ValueBp = -500 } }, new ScenarioChange { SetAssumption = new() { Assumption = AssumptionKey.Inflation, ValueBp = 400 } });

        var run = await scene.RunAsync(scenario);

        Assert.Equal(new ReplacedGrowthRate { AccountId = scene.Shares.Id, Name = scene.Shares.Name, EnteredBp = 700, UsedBp = -500 }, Assert.Single(run.ReplacedGrowthRates));
        Assert.Equal((-500, 400, 300), (run.Assumptions.SharesGrowthBp, run.Assumptions.InflationBp, run.Assumptions.WageGrowthBp));
        Assert.Equal([AssumptionKey.SharesGrowth, AssumptionKey.Inflation], run.ChangedAssumptions);
        Assert.Empty((await scene.RunAsync()).ReplacedGrowthRates);
    }

    [Fact]
    public async Task What_is_wrong_is_said_field_by_field()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Any");
        var url = $"/prospera/v1/scenarios/{scenario.Id}/changes";
        var (everyday, loan) = (scene.Everyday.Id, scene.Loan.Id);
        (ScenarioChange?, string[])[] wrong =
        [
            (null, ["change"]),
            (new(), ["change"]),
            (new() { SetRate = new() { AccountId = everyday, RateBp = 5001 } }, ["account_id", "from", "rate_bp"]),
            (new() { ShiftRates = new() }, ["scope", "from", "delta_bp"]),
            (new() { SetRepayment = new() { LoanId = loan, From = Day(2027, 1, 1), RepaymentCents = -1, Frequency = Frequency.Once } }, ["repayment_cents", "frequency"]),
            (new() { Refinance = new() { LoanId = loan, On = Day(2027, 1, 1), TermEnds = Day(2027, 1, 1), CostsCents = 1 } }, ["term_ends", "costs_from_account_id"]),
            (new() { OneOff = new() { On = Day(2027, 1, 1), AmountCents = 1, Name = "Gift" } }, ["from_account_id"]),
            (new() { ChangeFlow = new() { FlowId = scene.Pay.Id, From = Day(2027, 1, 1), AmountCents = 1, PercentBp = 1 } }, ["flow_id", "amount_cents"]),
            (new() { ChangeSpending = new() { From = Day(2027, 2, 1), To = Day(2027, 1, 1), WeeklyCents = 1 } }, ["to", "weekly_cents"]),
            (new() { ChangePay = new() { PayId = scene.Bill.Id, From = Day(2027, 1, 1) } }, ["pay_id", "gross_yearly_cents"]),
            (new() { BuyCar = new() { On = Day(2027, 1, 1), Name = "Car", PriceCents = 1, DepositCents = 2, DepositFromAccountId = everyday, Months = 0, Frequency = Frequency.Monthly } }, ["deposit_cents", "owners", "months"]),
            (new() { SetAssumption = new() }, ["assumption"]),
        ];

        foreach (var (change, fields) in wrong)
            Assert.Equal(fields.Order(), WrongFields(await scene.Home.PostRawAsync(url, new AddChangeRequest { Change = change }).AssertRefusedAsync(StatusCode.InvalidArgument)).Order());

        Assert.Empty((await scene.Api.GetScenarioAsync(scenario.Id, Ct)).Changes);
        Assert.Equal(["name"], WrongFields(await scene.Home.PostRawAsync("/prospera/v1/scenarios", new CreateScenarioRequest()).AssertRefusedAsync(StatusCode.InvalidArgument)));

        // Older copies are refused, and so is another kind.
        scenario = await scene.Api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = new() { EndFlow = new() { FlowId = scene.Bill.Id, On = Day(2027, 3, 1) } } }, Ct);
        var saved = scenario.Changes[0];
        var later = saved.Clone();
        later.EndFlow.On = Day(2027, 4, 1);
        await scene.Api.UpdateChangeAsync(new() { ScenarioId = scenario.Id, Id = saved.Id, Change = later }, Ct);
        await scene.Home.PutRawAsync($"{url}/{saved.Id}", new UpdateChangeRequest { Change = later }).AssertRefusedAsync(StatusCode.Aborted);
        var now = (await scene.Api.GetScenarioAsync(scenario.Id, Ct)).Changes[0];
        Assert.Equal(["change"], WrongFields(await scene.Home.PutRawAsync($"{url}/{saved.Id}",
            new UpdateChangeRequest { Change = new() { Version = now.Version, SetAssumption = new() { Assumption = AssumptionKey.Inflation } } }).AssertRefusedAsync(StatusCode.InvalidArgument)));
        await scene.Api.UpdateScenarioAsync(new() { Id = scenario.Id, Version = scenario.Version, Name = "Other" }, Ct);
        await scene.Home.PutRawAsync($"/prospera/v1/scenarios/{scenario.Id}", new UpdateScenarioRequest { Version = scenario.Version, Name = "Third" }).AssertRefusedAsync(StatusCode.Aborted);
    }

    [Fact]
    public async Task A_copy_changes_what_its_own_purchase_brought()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Terrace", new ScenarioChange
        {
            BuyProperty = new()
            {
                On = Day(2027, 2, 1), Name = "Terrace", PriceCents = 60_000_000, DepositCents = 12_000_000, DepositFromAccountId = scene.Everyday.Id, CostsCents = 2_500_000, RateBp = 640, Years = 30,
                RepaymentType = RepaymentType.PrincipalAndInterest, PaidFromAccountId = scene.Everyday.Id, Owners = { new AccountOwner { PersonId = scene.Home.Alex.Id, BasisPoints = 10000 } }, GrowthBp = 400,
                YearlyCostsCents = 600_000, Investment = true, WeeklyRentCents = 53_300,
            },
        });
        var id = Guid.Parse(scenario.Changes[0].Id);
        foreach (var part in new[] { "rent", "running costs" })
        {
            scenario = await scene.Api.AddChangeAsync(new()
            {
                ScenarioId = scenario.Id, Change = new() { ChangeFlow = new() { FlowId = ScenarioApplier.Part(id, part).ToString(), From = Day(2027, 3, 1), PercentBp = 9000 } },
            }, Ct);
        }

        var copy = await scene.Api.CopyScenarioAsync(new() { Id = scenario.Id, Name = "Terrace again" }, Ct);

        var (first, second) = (await scene.RunAsync(scenario), await scene.RunAsync(copy));
        Assert.Empty(second.LeftOut);
        Assert.Equal(first.Points, second.Points);
        // 90% of $533.00.
        var rent = await scene.Api.ListForecastEventsAsync(new() { Years = 1, ScenarioIds = { copy.Id }, Kind = ForecastEventKind.IncomeIn, From = Day(2027, 3, 1), To = Day(2027, 3, 31) }, Ct);
        Assert.NotEmpty(rent.Events);
        Assert.All(rent.Events, e => Assert.Equal(47_970, e.AmountCents));
    }

    [Fact]
    public async Task A_pay_that_comes_once_can_be_added()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var scenario = await scene.ScenarioAsync("Bonus", new ScenarioChange
        {
            AddPay = new() { Name = "Bonus", PersonId = scene.Home.Alex.Id, AccountId = scene.Everyday.Id, GrossYearlyCents = 1_000_000, Frequency = Frequency.Once, First = Day(2027, 3, 15) },
        });

        // On a salary of $96,000: $10,000 less 30% and 2% for Medicare.
        var paid = (await scene.Api.ListForecastEventsAsync(new() { Years = 1, ScenarioIds = { scenario.Id }, Kind = ForecastEventKind.PayIn }, Ct)).Events.Where(e => e.ChangeId == scenario.Changes[0].Id);
        Assert.Equal((680_000L, Day(2027, 3, 15)), (Assert.Single(paid).AmountCents, paid.Single().Date));
        Assert.Equal(1_000_000, (await scene.RunAsync(scenario)).TaxYears.Single().Lines.Single(l => l.Label == "Bonus").Cents);
        Assert.Equal(["net_per_pay_cents"], WrongFields(await scene.Home.PostRawAsync($"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest
        {
            Change = new() { AddPay = new() { Name = "Bonus", PersonId = scene.Home.Alex.Id, AccountId = scene.Everyday.Id, GrossYearlyCents = 1_000_000, Frequency = Frequency.Once, First = Day(2027, 3, 15), NetPerPayCents = 1_000_001 } },
        }).AssertRefusedAsync(StatusCode.InvalidArgument)));
    }

    /// <summary>Whatever is typed is saved, refused with a reason, or left out: never an unexpected error.</summary>
    [Fact]
    public async Task Extreme_figures_and_dates_never_break_a_change()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var (everyday, loan) = (scene.Everyday.Id, scene.Loan.Id);
        long[] amounts = [long.MinValue, -1, 0, 1, 10_000_000_000_000, long.MaxValue];
        int[] numbers = [int.MinValue, -5000, 0, 1, 5000, int.MaxValue];
        Date[] days = [Day(1900, 1, 1), Day(2027, 1, 1), Day(9999, 12, 31)];
        AccountOwner[] owner = [new() { PersonId = scene.Home.Alex.Id, BasisPoints = 10000 }];
        var asked = new List<ScenarioChange>();
        for (var i = 0; i < 6; i++)
        {
            var (cents, number) = (amounts[i], numbers[i]);
            foreach (var on in days)
            {
                foreach (var often in new[] { Frequency.Once, Frequency.Weekly, Frequency.Yearly })
                {
                    asked.Add(new() { AddPay = new() { Name = "Pay", PersonId = scene.Home.Alex.Id, AccountId = everyday, GrossYearlyCents = cents, SacrificePerPayCents = i % 2, NetPerPayCents = cents, Frequency = often, First = on, Last = on } });
                    asked.Add(new() { AddPay = new() { Name = "Pay", PersonId = scene.Home.Alex.Id, AccountId = everyday, GrossYearlyCents = 100, SacrificePerPayCents = cents, NetPerPayCents = cents, Frequency = often, First = on } });
                    asked.Add(new() { AddFlow = new() { Name = "Flow", Kind = RecurringKind.Bill, AccountId = everyday, AmountCents = cents, Frequency = often, First = on, Indexation = Indexation.Own, OwnRateBp = number } });
                    asked.Add(new() { SetRepayment = new() { LoanId = loan, From = on, RepaymentCents = cents, Frequency = often } });
                    asked.Add(new() { BuyCar = new() { On = on, Name = "Car", PriceCents = cents, DepositCents = i % 3, DepositFromAccountId = everyday, RateBp = number, Months = number, Frequency = often, PaidFromAccountId = everyday, DepreciationBp = number, Owners = { owner } } });
                }

                asked.Add(new() { SetRate = new() { AccountId = loan, From = on, RateBp = number } });
                asked.Add(new() { ShiftRates = new() { Scope = RateScope.Both, From = on, DeltaBp = number } });
                asked.Add(new() { SetRepaymentType = new() { LoanId = loan, From = on, RepaymentType = RepaymentType.InterestOnly, InterestOnlyUntil = on } });
                asked.Add(new() { Refinance = new() { LoanId = loan, On = on, RateBp = number, TermEnds = Day(9999, 12, 31), CostsCents = cents, CostsFromAccountId = everyday } });
                asked.Add(new() { OneOff = new() { On = on, FromAccountId = everyday, AmountCents = cents, Name = "Once" } });
                asked.Add(new() { ChangeFlow = new() { FlowId = scene.Bill.Id, From = on, PercentBp = number } });
                asked.Add(new() { EndFlow = new() { FlowId = scene.Bill.Id, On = on } });
                asked.Add(new() { ChangeSpending = new() { From = on, To = on, PercentBp = number } });
                asked.Add(new() { ChangePay = new() { PayId = scene.Pay.Id, From = on, GrossYearlyCents = cents, PercentBp = number } });
                asked.Add(new()
                {
                    BuyProperty = new()
                    {
                        On = on, Name = "Home", PriceCents = cents, DepositCents = i % 3, DepositFromAccountId = everyday, CostsCents = cents, RateBp = number, Years = number, RepaymentType = RepaymentType.InterestOnly,
                        InterestOnlyYears = number, PaidFromAccountId = everyday, Owners = { owner }, GrowthBp = number, YearlyCostsCents = cents, Investment = true, WeeklyRentCents = cents, CapitalWorksYearlyCents = cents,
                    },
                });
            }

            asked.Add(new() { SetAssumption = new() { Assumption = AssumptionKey.Inflation, ValueBp = number } });
        }

        var broken = new List<string>();
        var kept = 0;
        foreach (var change in asked)
        {
            var scenario = await scene.ScenarioAsync("Extreme");
            using var added = await scene.Home.PostRawAsync($"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest { Change = change });
            if ((int)added.StatusCode >= 500) broken.Add($"{(int)added.StatusCode} adding {change}");
            if (added.IsSuccessStatusCode)
            {
                kept++;
                using var run = await scene.Home.PostRawAsync("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1, ScenarioIds = { scenario.Id } });
                if ((int)run.StatusCode >= 500) broken.Add($"{(int)run.StatusCode} running {change}");
            }

            await scene.Api.DeleteScenarioAsync(scenario.Id, Ct);
        }

        Assert.Empty(broken);
        Assert.InRange(kept, 50, asked.Count - 50);
    }

    [Fact]
    public async Task Rates_and_repayments_need_a_loan_with_its_terms_entered()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var asked = scene.Home.NewAccount(AccountKind.CarLoan, -1_000_000);
        asked.Source = BalanceSource.Transactions;
        var bare = await scene.Home.AddAsync(asked);
        var saver = await scene.Home.AddAsync(AccountKind.Savings);
        var scenario = await scene.ScenarioAsync("Any");
        var from = Day(2027, 3, 1);
        (ScenarioChange, string)[] wrong =
        [
            (new() { SetRate = new() { AccountId = bare.Id, From = from, RateBp = 500 } }, "account_id"),
            (new() { SetRate = new() { AccountId = saver.Id, From = from, RateBp = 500 } }, "account_id"),
            (new() { SetRepayment = new() { LoanId = bare.Id, From = from, RepaymentCents = 100 } }, "loan_id"),
            (new() { SetRepaymentType = new() { LoanId = bare.Id, From = from, RepaymentType = RepaymentType.PrincipalAndInterest } }, "loan_id"),
            (new() { Refinance = new() { LoanId = bare.Id, On = from, RateBp = 500, TermEnds = Day(2040, 1, 1) } }, "loan_id"),
        ];

        foreach (var (change, field) in wrong)
        {
            var refusal = await scene.Home.PostRawAsync($"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest { Change = change }).AssertRefusedAsync(StatusCode.InvalidArgument);
            Assert.Equal([field], WrongFields(refusal));
            Assert.Contains("terms", refusal.ToString());
        }
    }

    [Fact]
    public async Task A_persons_everyday_spending_is_called_that()
    {
        await using var scene = await Scene.CreateAsync(fixture);
        var own = await scene.Home.AddAsync(opening: 5_000_000);
        await scene.Home.SpendAsync(own, Day(2026, 12, 1), -10_000);
        await scene.Home.SpendAsync(own, Day(2026, 12, 20), -10_000);

        var scenario = await scene.ScenarioAsync("Less", new ScenarioChange { ChangeSpending = new() { SpendingId = scene.Home.Alex.Id, From = Day(2027, 3, 1), PercentBp = 9000 } });

        Assert.Equal($"Change {scene.Home.Alex.DisplayName}'s everyday spending", scenario.Changes[0].Summary);
        Assert.Contains((await scene.Home.ChangesAsync(scenario.Id)).SelectMany(c => c.Fields), f => f.NewValue == $"{scene.Home.Alex.DisplayName}'s everyday spending");
    }
}
