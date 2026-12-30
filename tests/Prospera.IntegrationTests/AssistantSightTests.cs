using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using static Prospera.IntegrationTests.AssistantScene;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// Whose figures an assistant is told (Prospera's ADR-0006): its own person's and the joint ones, and what is only another person's once they have agreed too. Alex has agreed and asks; Sam hasn't.
/// Everything of Sam's has ZQSAM in its name and an amount that is nowhere else.
/// </summary>
public class AssistantSightTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private const string Mark = "ZQSAM";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What is Sam's, as it is added.</summary>
    private sealed class Theirs
    {
        public Account Card { get; set; } = null!;
        public Account Savings { get; set; } = null!;
        public Account Loan { get; set; } = null!;
        public Budget Budget { get; set; } = null!;
        public Envelope Envelope { get; set; } = null!;
        public RecurringItem Pay { get; set; } = null!;
        public RecurringItem Bill { get; set; } = null!;
        public Scenario WhatIf { get; set; } = null!;
    }

    /// <summary>A joint account that both pay into and from, beside what the scene has.</summary>
    private static async Task<(Account Joint, Category Food)> ShareAsync(AssistantScene scene)
    {
        var food = await scene.Home.AddCategoryAsync();
        var request = scene.Home.NewJointAccount(opening: 400_000);
        request.Name = "Joint";
        var joint = await scene.Home.AddAsync(request);
        await scene.Home.SpendAsync(joint, Day(2026, 11, 12), -6_400, "ZQDESCRIPTION joint", food.Id);
        await scene.Sam.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = joint.Id, Date = Day(2026, 11, 13), AmountCents = -3_700, Description = "ZQDESCRIPTION joint too", CategoryId = food.Id });
        return (joint, food);
    }

    private static CreateAccountRequest OfSam(AssistantScene scene, string name, AccountKind kind = AccountKind.Transaction, long opening = 0)
    {
        var request = scene.Home.NewAccount(kind, opening);
        (request.Name, request.Institution, request.Owners[0].PersonId) = ($"{Mark} {name}", $"{Mark} bank", scene.Home.Sam.Id);
        return request;
    }

    private static async Task<string> IncomeAsync(Household home) => (await home.GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.First(c => c.Kind == CategoryKind.Income).Id;

    /// <summary>Everything that can be Sam's alone, one thing after another, with what each is.</summary>
    private static IEnumerable<(string What, Func<Task> Do)> Steps(AssistantScene scene, Theirs theirs, Account joint, Category food)
    {
        var (home, sam) = (scene.Home, scene.Home.Sam.Id);
        var spent = (Transaction)null!;

        yield return ("an account", async () => theirs.Card = await home.AddAsync(OfSam(scene, "card", opening: 777_123)));
        yield return ("savings with interest", async () =>
        {
            theirs.Savings = await home.AddAsync(OfSam(scene, "savings", AccountKind.Savings, 8_881_234));
            await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{theirs.Savings.Id}/terms", new SetAccountTermsRequest { Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 470 } } } });
        });
        yield return ("a purchase", async () => spent = await home.SpendAsync(theirs.Card, Day(2026, 11, 14), -91_117, $"{Mark} shop", food.Id));
        yield return ("a purchase with no category", () => home.SpendAsync(theirs.Card, Day(2026, 12, 21), -1_313, $"{Mark} unsorted"));
        yield return ("a transfer between two of theirs", async () =>
        {
            var left = await home.SpendAsync(theirs.Card, Day(2026, 11, 16), -22_229, $"{Mark} moved");
            await LinkAsync(home, left, await home.SpendAsync(theirs.Savings, Day(2026, 11, 16), 22_229, $"{Mark} moved"));
        });
        yield return ("a loan", async () =>
        {
            var owed = OfSam(scene, "loan", AccountKind.OtherLoan, -1_919_191);
            owed.Source = BalanceSource.Transactions;
            theirs.Loan = await home.AddAsync(owed);
            await home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{theirs.Loan.Id}/terms", new SetAccountTermsRequest
            {
                Loan = new()
                {
                    Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 890 } }, TermEnds = Day(2031, 6, 30), RepaymentType = RepaymentType.PrincipalAndInterest,
                    RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 9), PaidFromAccountId = theirs.Card.Id,
                },
            });
        });
        yield return ("pay", async () => theirs.Pay = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = $"{Mark} pay", Kind = RecurringKind.Income, AccountId = theirs.Card.Id, PersonId = sam, CategoryId = await IncomeAsync(home), AmountCents = 313_137, Frequency = Frequency.Fortnightly, FirstDue = Day(2026, 12, 11), MatchText = $"{Mark} PAY",
        }));
        yield return ("pay into the joint account", async () => await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = $"{Mark} side job", Kind = RecurringKind.Income, AccountId = joint.Id, PersonId = sam, CategoryId = await IncomeAsync(home), AmountCents = 41_417, Frequency = Frequency.Weekly, FirstDue = Day(2026, 12, 11), MatchText = $"{Mark} SIDE",
        }));
        yield return ("tax", () => home.PutAsync<PersonTax>($"/prospera/v1/people/{sam}/tax", new SetPersonTaxRequest { OtherDeductionsYearlyCents = 313_100 }));
        yield return ("a bill", async () => theirs.Bill = await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = $"{Mark} bill", Kind = RecurringKind.Bill, AccountId = theirs.Card.Id, CategoryId = food.Id, AmountCents = -17_171, Frequency = Frequency.Monthly, FirstDue = Day(2026, 12, 12), MatchText = $"{Mark} BILL",
        }));
        yield return ("a regular transfer to the joint account", () => home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = $"{Mark} share", Kind = RecurringKind.Transfer, AccountId = theirs.Card.Id, OtherAccountId = joint.Id, AmountCents = -61_616, Frequency = Frequency.Fortnightly, FirstDue = Day(2026, 12, 13), MatchText = $"{Mark} SHARE",
        }));
        yield return ("an envelope", async () =>
        {
            theirs.Budget = (await home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets.Single(b => b.PersonId == sam);
            theirs.Envelope = await home.PostAsync<Envelope>($"/prospera/v1/budgets/{theirs.Budget.Id}/envelopes", new CreateEnvelopeRequest
            {
                BudgetId = theirs.Budget.Id, Name = $"{Mark} fun", Kind = EnvelopeKind.Spending, WeeklyCents = 5_551, StartWeek = Day(2026, 12, 21), CategoryIds = { food.Id },
            });
        });
        yield return ("a goal", () => home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = $"{Mark} boat", AccountId = theirs.Savings.Id, TargetCents = 9_999_111, TargetDate = Day(2028, 12, 31) }));
        yield return ("shares", async () =>
        {
            var request = OfSam(scene, "shares", AccountKind.Shares);
            request.Source = BalanceSource.Holdings;
            var held = await home.AddAsync(request);
            await home.PostAsync<HoldingEntry>("/prospera/v1/holdings/entries", new CreateEntryRequest
            {
                AccountId = held.Id, NewSecurity = new() { Code = "ZQSM", Name = $"{Mark} fund", Exchange = SecurityExchange.Asx, Kind = SecurityKind.Etf }, Kind = HoldingEntryKind.Buy, Date = Day(2026, 12, 10), UnitsE8 = 1_000_000_000, AmountCents = 777_777,
            });
        });
        yield return ("a value that was typed", async () =>
        {
            var fund = OfSam(scene, "super", AccountKind.Super);
            fund.Source = BalanceSource.Values;
            await home.RecordAsync(await home.AddAsync(fund), Day(2026, 6, 30), 6_161_616);
        });
        yield return ("a what-if about their loan", async () =>
        {
            theirs.WhatIf = await home.PostAsync<Scenario>("/prospera/v1/scenarios", new CreateScenarioRequest { Name = $"{Mark} refinance", Note = "" });
            await home.PostAsync<Scenario>($"/prospera/v1/scenarios/{theirs.WhatIf.Id}/changes", new AddChangeRequest { Change = new() { SetRepayment = new() { LoanId = theirs.Loan.Id, From = Day(2027, 2, 1), RepaymentCents = 71_717 } } });
        });
        yield return ("a what-if they made about a joint account", async () =>
        {
            var made = await scene.Sam.CallAsync<Scenario>(HttpMethod.Post, "/prospera/v1/scenarios", new CreateScenarioRequest { Name = $"{Mark} idea", Note = "" });
            await scene.Sam.CallAsync<Scenario>(HttpMethod.Post, $"/prospera/v1/scenarios/{made.Id}/changes", new AddChangeRequest { Change = new() { ShiftRates = new() { Scope = RateScope.VariableLoans, From = Day(2027, 2, 1), DeltaBp = 33 } } });
        });
        yield return ("a purchase taken away", async () => (await home.DeleteRawAsync($"/prospera/v1/transactions/{spent.Id}")).EnsureSuccessStatusCode());
        yield return ("their own agreement ending", () => scene.StopAsync(scene.Sam));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_answer_changes_with_what_is_only_someone_elses_who_hasnt_agreed(bool sharing)
    {
        await using var scene = await CreateAsync(fixture);
        var (joint, food) = await ShareAsync(scene);
        if (sharing) await SharingAsync(scene, food);
        await scene.AllowAsync(scene.Home.Client);
        await using var client = await scene.ConnectAsync(fixture);
        var told = await AnswersAsync(scene, client, joint);
        // Every answer about figures says that it isn't the whole household. The categories are everyone's.
        foreach (var (asked, answer) in told) Assert.True(answer.StartsWith("{\"covers\":\"Not the whole household: ", StringComparison.Ordinal) != asked.EndsWith("list_categories", StringComparison.Ordinal), asked);

        var theirs = new Theirs();
        foreach (var (what, act) in Steps(scene, theirs, joint, food))
        {
            await act();
            await SameAsync(scene, client, joint, told, what);
        }

        // It isn't that nothing was there: once Sam agrees too, all of it is told, and nothing says that anything is left out.
        await scene.AllowAsync(scene.Sam);
        var all = await AnswersAsync(scene, client, joint);
        foreach (var (asked, answer) in all) Assert.False(answer.Contains("\"covers\"", StringComparison.Ordinal), asked);
        foreach (var tool in (string[])["get_overview", "get_net_worth", "list_accounts", "list_bills", "list_goals", "list_what_ifs", "get_forecast"])
        {
            var part = JsonNode.Parse(told.Single(a => a.Key.EndsWith(" " + tool, StringComparison.Ordinal)).Value)!.AsObject();
            part.Remove("covers");
            Assert.False(JsonNode.DeepEquals(part, JsonNode.Parse(all.Single(a => a.Key.EndsWith(" " + tool, StringComparison.Ordinal)).Value)), tool);
        }

        foreach (var tool in (string[])["list_accounts", "list_bills", "list_goals", "list_what_ifs"]) Assert.Contains(Mark, all.Single(a => a.Key.EndsWith(" " + tool, StringComparison.Ordinal)).Value, StringComparison.Ordinal);
    }

    /// <summary>A payment on a joint account counts whoever it was made by or to. Which of someone's accounts is at its other end, and whether the two are linked yet, isn't told.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_transfer_with_an_account_that_isnt_seen_counts_the_same_however_it_was_put_down(bool sharing)
    {
        await using var scene = await CreateAsync(fixture);
        var (joint, food) = await ShareAsync(scene);
        if (sharing) await SharingAsync(scene, food);
        var home = scene.Home;
        var (one, two) = (await home.AddAsync(OfSam(scene, "one", opening: 500_000)), await home.AddAsync(OfSam(scene, "two", AccountKind.Savings, 500_000)));
        await scene.AllowAsync(home.Client);
        await using var client = await scene.ConnectAsync(fixture);
        var gave = await home.SpendAsync(joint, Day(2026, 11, 18), 45_454, "ZQDESCRIPTION in");
        var took = await home.SpendAsync(joint, Day(2026, 11, 19), -23_232, "ZQDESCRIPTION out");
        foreach (var row in new[] { gave, took }) await home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = one.Id });
        var told = await AnswersAsync(scene, client, joint);

        // The other side comes in with Sam's own records, and is linked.
        var sent = await home.SpendAsync(one, Day(2026, 11, 18), -45_454, $"{Mark} out");
        await LinkAsync(home, sent, gave);
        await SameAsync(scene, client, joint, told, "the money in is linked");
        var got = await home.SpendAsync(one, Day(2026, 11, 19), 23_232, $"{Mark} in");
        await LinkAsync(home, got, took);
        await SameAsync(scene, client, joint, told, "the money out is linked");

        // It was with another account of Sam's.
        foreach (var row in new[] { gave, took })
        {
            await home.PostAsync<UnlinkTransferResponse>($"/prospera/v1/transactions/{row.Id}:unlinkTransfer", new UnlinkTransferRequest { TransactionId = row.Id });
            await home.PostAsync<Transaction>($"/prospera/v1/transactions/{row.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = two.Id });
        }

        await SameAsync(scene, client, joint, told, "it was with another account");
    }

    /// <summary>Links the two, unless Prospera has by itself.</summary>
    private static async Task LinkAsync(Household home, Transaction side, Transaction other)
    {
        if ((await home.ReadAsync(side)).TransferTransactionId == other.Id) return;
        var (left, arrived) = side.AmountCents < 0 ? (side, other) : (other, side);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = left.Id, InId = arrived.Id });
    }

    /// <summary>The totals of a joint account are whole: a payment from it counts whoever made it.</summary>
    [Fact]
    public async Task What_is_paid_from_a_joint_account_counts_whoever_paid_it()
    {
        await using var scene = await CreateAsync(fixture);
        var (joint, food) = await ShareAsync(scene);
        await scene.AllowAsync(scene.Home.Client);
        await using var client = await scene.ConnectAsync(fixture);
        var spending = new Dictionary<string, object?> { ["from"] = "2026-11", ["to"] = "2026-11" };

        var before = await SayAsync(client, "get_spending", spending);
        await scene.Sam.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = joint.Id, Date = Day(2026, 11, 20), AmountCents = -10_000, Description = "ZQDESCRIPTION", CategoryId = food.Id });
        var after = await SayAsync(client, "get_spending", spending);

        // Alex's shop has 4,400 of its own.
        Assert.Contains("10100", before, StringComparison.Ordinal);
        Assert.Contains("20100", after, StringComparison.Ordinal);
        Assert.Contains("\"Joint\"", await SayAsync(client, "list_accounts", []), StringComparison.Ordinal);
    }

    /// <summary>Asked for by its id, something of Sam's is as something that was never there, to the letter.</summary>
    [Fact]
    public async Task Something_that_isnt_seen_reads_as_something_that_doesnt_exist()
    {
        await using var scene = await CreateAsync(fixture);
        var (joint, food) = await ShareAsync(scene);
        var theirs = new Theirs();
        foreach (var (what, act) in Steps(scene, theirs, joint, food).Where(s => s.What != "their own agreement ending")) await act();
        await scene.AllowAsync(scene.Home.Client);
        await using var client = await scene.ConnectAsync(fixture);
        const string From = "2027-02-01";
        var everyday = scene.Everyday.Id;
        var asks = new List<(string What, string Id, string Tool, Func<string, Dictionary<string, object?>> With)>
        {
            ("budget", theirs.Budget.Id, "get_budget", id => new() { ["budget"] = id }),
            ("budget's month", theirs.Budget.Id, "get_budget", id => new() { ["budget"] = id, ["month"] = "2026-11" }),
            ("what-if", theirs.WhatIf.Id, "compare_what_ifs", id => new() { ["ids"] = new[] { id }, ["years"] = 5 }),
            ("what-if beside one that is seen", theirs.WhatIf.Id, "compare_what_ifs", id => new() { ["ids"] = new[] { scene.Rates.Id, id }, ["years"] = 5 }),
            Try("bill to stop", theirs.Bill.Id, id => new { kind = "stop_bill_or_income", item_id = id, from = From }),
            Try("bill to change", theirs.Bill.Id, id => new { kind = "change_bill_or_income", item_id = id, from = From, percent_bp = 11_000 }),
            Try("income", theirs.Pay.Id, id => new { kind = "change_bill_or_income", item_id = id, from = From, amount_cents = 100_000 }),
            Try("envelope", theirs.Envelope.Id, id => new { kind = "change_spending", envelope_id = id, from = From, amount_cents = 15_000 }),
            Try("loan's rate", theirs.Loan.Id, id => new { kind = "set_rate", account_id = id, from = From, rate_bp = 550 }),
            Try("loan's repayment", theirs.Loan.Id, id => new { kind = "set_repayment", account_id = id, from = From, amount_cents = 300_000 }),
            Try("loan to refinance", theirs.Loan.Id, id => new { kind = "refinance", account_id = id, from = From, rate_bp = 500, until = "2030-02-01", costs_cents = 100_000, from_account_id = everyday }),
            Try("account a bill is paid from", theirs.Card.Id, id => new { kind = "new_bill", name = "Gym", from = From, amount_cents = 5_000, how_often = "monthly", account_id = id }),
            Try("account to pay from once", theirs.Card.Id, id => new { kind = "one_off", name = "Trip", from = From, amount_cents = 50_000, from_account_id = id }),
            Try("account to pay to", theirs.Savings.Id, id => new { kind = "new_transfer", name = "Extra", from = From, amount_cents = 5_000, how_often = "monthly", account_id = everyday, to_account_id = id }),
            Try("account a deposit is from", theirs.Savings.Id, id => new { kind = "buy_car", name = "Car", from = From, price_cents = 3_000_000, deposit_cents = 500_000, from_account_id = id, account_id = everyday, rate_bp = 800, months = 60, how_often = "monthly", growth_bp = -1_500, owners = new[] { new { person_id = scene.Home.Alex.Id, share_bp = 10_000 } } }),
        };

        foreach (var (what, id, tool, with) in asks)
        {
            var nothing = Guid.NewGuid().ToString();
            var (refused, text) = await CallAsync(client, tool, with(id));
            var (nothingRefused, nothingText) = await CallAsync(client, tool, with(nothing));
            Assert.True((refused, text.Replace(id, "ID", StringComparison.Ordinal)) == (nothingRefused, nothingText.Replace(nothing, "ID", StringComparison.Ordinal)), $"{what}: {text} / {nothingText}");
            Assert.True(refused, what);
            Assert.DoesNotContain(Mark, text, StringComparison.Ordinal);
        }

        // Straight at the API, as a tool would ask.
        using var assistant = await scene.AssistantAsync(fixture);
        var (statusOfTheirs, theirsSaid) = await PeriodAsync(theirs.Budget.Id);
        var (statusOfNothing, nothingSaid) = await PeriodAsync(Guid.NewGuid().ToString());
        Assert.Equal((statusOfNothing, nothingSaid), (statusOfTheirs, theirsSaid));

        // With Sam's yes each of them answers.
        await scene.AllowAsync(scene.Sam);
        foreach (var (what, id, tool, with) in asks)
        {
            var (refused, text) = await CallAsync(client, tool, with(id));
            Assert.False(refused, $"{what}: {text}");
        }

        async Task<(System.Net.HttpStatusCode Status, string Said)> PeriodAsync(string budget)
        {
            using var answer = await assistant.GetAsync($"/prospera/v1/budgets/{budget}/period?view=BUDGET_VIEW_WEEK", Ct);
            Assert.False(answer.IsSuccessStatusCode);
            return (answer.StatusCode, (await answer.Content.ReadAsStringAsync(Ct)).Replace(budget, "ID", StringComparison.Ordinal));
        }

        static (string, string, string, Func<string, Dictionary<string, object?>>) Try(string what, string id, Func<string, object> change) => (what, id, "try_what_if", i => new() { ["years"] = 5, ["changes"] = new[] { change(i) } });
    }

    /// <summary>A rule goes after every other, so that it changes how nobody else's payments are sorted. What the assistant is told is the same as when there were no others.</summary>
    [Fact]
    public async Task A_new_rule_goes_after_those_that_arent_seen_and_says_nothing_of_them()
    {
        await using var scene = await CreateAsync(fixture);
        var home = scene.Home;
        var (one, two, three) = (await home.AddCategoryAsync(), await home.AddCategoryAsync(), await home.AddCategoryAsync());
        var card = await home.AddAsync(OfSam(scene, "card", opening: 500_000));
        var seen = await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = "seen", CategoryId = one.Id });
        await scene.AllowAsync(home.Client);
        await using var client = await scene.ConnectAsync(fixture);
        var before = await AddAsync("before");
        var hidden = new List<CategoryRule>();
        foreach (var (text, category) in new[] { ($"{Mark} bakery", two), ($"{Mark} bak", one) })
        {
            hidden.Add(await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = text, AccountId = card.Id, CategoryId = category.Id }));
        }

        var after = await AddAsync(Mark);

        Assert.Equal(before, after);
        var rules = (await home.GetAsync<ListRulesResponse>("/prospera/v1/rules")).Rules;
        Assert.Equal([seen.Id, hidden[0].Id, hidden[1].Id], rules.Where(r => r.Text != "before" && r.Text != Mark).Select(r => r.Id));
        Assert.Equal(Mark, rules[^1].Text);
        var positions = await fixture.WithDatabaseAsync(db => db.CategoryRules.OrderBy(r => r.Position).Select(r => r.Position).ToListAsync(Ct), scene.Host);
        Assert.Equal(positions.Distinct(), positions);
        // Sam's payments go where they went before.
        var paid = await home.SpendAsync(card, Day(2026, 12, 23), -1_234, $"{Mark} bakery");
        var other = await home.SpendAsync(card, Day(2026, 12, 23), -1_235, $"{Mark} baker");
        await home.PostAsync<ApplyRulesResponse>("/prospera/v1/rules:apply", new ApplyRulesRequest());
        Assert.Equal((two.Id, one.Id), ((await home.ReadAsync(paid)).CategoryId, (await home.ReadAsync(other)).CategoryId));

        // Everything it was told, but for the call's own id.
        async Task<string> AddAsync(string text)
        {
            var (_, held) = await CallAsync(client, "add_rule", new() { ["text"] = text, ["category"] = three.Id });
            var call = held.Split('"')[1];
            await AssistantDoor.AnswerAsync(home.Client);
            return held.Replace(call, "", StringComparison.Ordinal) + await SayAsync(client, "check_on_call", new() { ["callId"] = call });
        }
    }

    /// <summary>Foyer's own search and what needs a look have nothing of Prospera's for an assistant, and so nothing of Sam's.</summary>
    [Fact]
    public async Task Searching_finds_nothing_of_someone_elses()
    {
        await using var scene = await CreateAsync(fixture);
        var (joint, food) = await ShareAsync(scene);
        foreach (var (_, act) in Steps(scene, new(), joint, food).Where(s => s.What != "their own agreement ending")) await act();
        await scene.AllowAsync(scene.Home.Client);
        await using var client = await scene.ConnectAsync(fixture);

        foreach (var (tool, with) in ((string, Dictionary<string, object?>)[])[("search_foyer", new() { ["words"] = Mark }), ("needs_a_look", [])])
        {
            var (_, text) = await CallAsync(client, tool, with);
            Assert.DoesNotContain(Mark, text.Replace($"\"{Mark}\"", "", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain("/prospera/", text, StringComparison.Ordinal);
        }
    }

    /// <summary>Each asks for themselves: what Alex and Sam are told has the joint account in common, and neither has the other's.</summary>
    [Fact]
    public async Task Each_persons_assistant_has_answers_of_its_own()
    {
        await using var scene = await CreateAsync(fixture);
        var (joint, _) = await ShareAsync(scene);
        await scene.Home.AddAsync(OfSam(scene, "card", opening: 777_123));
        await using var alexs = await scene.ConnectAsync(fixture);
        await using var sams = await scene.ConnectAsync(fixture, scene.SamSubject);

        await scene.AllowAsync(scene.Sam);
        var sam = (await SayAsync(sams, "list_accounts", []), await SayAsync(sams, "get_forecast", []));
        Assert.True((await CallAsync(alexs, "list_accounts", [])).Refused);
        await scene.StopAsync(scene.Sam);
        await scene.AllowAsync(scene.Home.Client);
        var alex = (await SayAsync(alexs, "list_accounts", []), await SayAsync(alexs, "get_forecast", []));

        Assert.Equal(["Home loan", "Joint", $"{Mark} card"], Names(sam.Item1));
        Assert.Contains("Everyday", Names(alex.Item1));
        Assert.Contains("Joint", Names(alex.Item1));
        Assert.DoesNotContain(Mark, alex.Item1, StringComparison.Ordinal);
        Assert.NotEqual(sam.Item2, alex.Item2);
        Assert.Equal(joint.Id, (string?)JsonNode.Parse(alex.Item1)!["accounts"]!.AsArray().Single(a => (string?)a!["name"] == "Joint")!["id"]);

        static IEnumerable<string?> Names(string answer) => JsonNode.Parse(answer)!["accounts"]!.AsArray().Select(a => (string?)a!["name"]).Order(StringComparer.Ordinal);
    }

    /// <summary>What was read while someone allowed it isn't given after they stopped.</summary>
    [Fact]
    public async Task An_answer_from_before_somebody_stopped_isnt_given()
    {
        await using var scene = await CreateAsync(fixture);
        await scene.BothAllowAsync();
        using var assistant = await scene.AssistantAsync(fixture);
        using var read = await assistant.GetAsync("/prospera/v1/accounts", Ct);
        read.EnsureSuccessStatusCode();
        var seen = Assert.Single(read.Headers.GetValues(Server.Assistant.AssistantAgreements.SeenHeader));
        Assert.Equal(new[] { scene.Home.Alex.Id, scene.Home.Sam.Id }.Order(StringComparer.Ordinal), seen.Split(',').Order(StringComparer.Ordinal));

        Assert.Equal(AssistantVerdict.Give, (await RecordAsync()).Verdict);
        await scene.StopAsync(scene.Sam);
        Assert.Equal(AssistantVerdict.Changed, (await RecordAsync()).Verdict);
        await scene.StopAsync(scene.Home.Client);
        Assert.Equal(AssistantVerdict.NotAgreed, (await RecordAsync()).Verdict);

        Task<RecordAssistantCallResponse> RecordAsync() => assistant.CallAsync<RecordAssistantCallResponse>(HttpMethod.Post, "/prospera/v1/assistant/calls", new RecordAssistantCallRequest { Tool = "list_accounts", Rows = 1, Seen = { seen } });
    }

    /// <summary>What Alex has of his own is told to him alone, and what is joint to both, as rows of the database.</summary>
    [Fact]
    public async Task The_narrowed_context_has_no_row_of_someone_elses()
    {
        await using var scene = await CreateAsync(fixture);
        var (joint, food) = await ShareAsync(scene);
        var theirs = new Theirs();
        foreach (var (_, act) in Steps(scene, theirs, joint, food).Where(s => s.What != "their own agreement ending")) await act();

        await fixture.WithDatabaseAsync(async db =>
        {
            db.Narrow(new(Guid.Parse(scene.Home.Alex.Id), []));
            // Before it knows what it sees, that is nothing.
            Assert.Empty(await db.Accounts.ToListAsync(Ct));
            await db.ReadSeenAsync(Ct);
            var accounts = await db.Accounts.Select(a => a.Name).ToListAsync(Ct);
            Assert.Contains("Joint", accounts);
            Assert.DoesNotContain(accounts, n => n.Contains(Mark, StringComparison.Ordinal));
            Assert.DoesNotContain(await db.Transactions.Select(t => t.Description).ToListAsync(Ct), d => d.Contains(Mark, StringComparison.Ordinal));
            Assert.DoesNotContain(await db.RecurringItems.Select(i => i.Name).ToListAsync(Ct), n => n.Contains(Mark, StringComparison.Ordinal));
            Assert.DoesNotContain(await db.Envelopes.Select(e => e.Name).ToListAsync(Ct), n => n.Contains(Mark, StringComparison.Ordinal));
            Assert.DoesNotContain(await db.Goals.Select(g => g.Name).ToListAsync(Ct), n => n.Contains(Mark, StringComparison.Ordinal));
            Assert.DoesNotContain(await db.Scenarios.Select(s => s.Name).ToListAsync(Ct), n => n.Contains(Mark, StringComparison.Ordinal));
            Assert.Empty(await db.Changes.ToListAsync(Ct));
            return 0;
        }, scene.Host);
    }

    private static async Task SharingAsync(AssistantScene scene, Category food)
    {
        var sharing = await scene.Home.GetAsync<SharedSpending>("/prospera/v1/sharing");
        await scene.Home.PutAsync<SharedSpending>("/prospera/v1/sharing", new SetSharingRequest
        {
            Version = sharing.Version, Choice = new() { On = true, From = sharing.Earliest, Categories = { new UsualFor { Id = food.Id, ForBudgetId = BudgetScene.Joint } } },
        });
    }

    private static async Task SameAsync(AssistantScene scene, McpClient client, Account joint, Dictionary<string, string> told, string what)
    {
        var now = await AnswersAsync(scene, client, joint);
        foreach (var (asked, answer) in told) Assert.True(answer == now[asked], $"{asked} tells of {what}: {answer} / {now[asked]}");
    }

    /// <summary>Every tool that looks, whole, with every kind of change tried.</summary>
    private static async Task<Dictionary<string, string>> AnswersAsync(AssistantScene scene, McpClient client, Account joint)
    {
        var answers = new Dictionary<string, string>();
        foreach (var (i, (tool, arguments)) in scene.Calls.Index()) answers.Add($"{i} {tool}", await SayAsync(client, tool, arguments));
        answers.Add("the joint budget's month", await SayAsync(client, "get_budget", new() { ["budget"] = BudgetScene.Joint, ["month"] = "2026-11" }));
        answers.Add("thirty years", await SayAsync(client, "get_forecast", new() { ["years"] = 30 }));
        foreach (var (kind, change) in scene.Changes.Append(new("paid from the joint account", new { kind = "new_bill", name = "Gym", from = "2027-02-01", amount_cents = 5_000, how_often = "monthly", account_id = joint.Id })))
        {
            answers.Add($"try {kind}", await SayAsync(client, "try_what_if", new() { ["years"] = 5, ["changes"] = new[] { change } }));
        }

        return answers;
    }

    private static async Task<string> SayAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var (refused, text) = await CallAsync(client, tool, arguments);
        Assert.False(refused, $"{tool}: {text}");
        return text;
    }
}
