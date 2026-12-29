using System.Net;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>
/// Two people with a card each, and a joint account that pays them. Every figure expected here was worked out by hand:
/// Alex's card takes $120.00 of groceries and $60.00 for the household, and $45.00 of Alex's own; Sam's takes $80.00 for the household and $30.00 of Sam's own.
/// In December the joint account pays Alex's card $180.00, one payment for two purchases, and Sam's $100.00, which is $20.00 more than was owed.
/// </summary>
public partial class SharedSpendingTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Month : IAsyncDisposable
    {
        public required BudgetScene Scene { get; init; }
        public required Envelope Envelope { get; init; }
        public required Category Groceries { get; init; }
        public required Account AlexCard { get; init; }
        public required Account SamCard { get; init; }
        public required Account SamEveryday { get; init; }
        public required string Alex { get; init; }
        public required string Sam { get; init; }
        public List<Transaction> Household { get; } = [];
        public required Transaction Own { get; init; }
        public ProsperaApiClient Api => Scene.Api;
        public Household Home => Scene.Home;

        public ValueTask DisposeAsync() => Scene.DisposeAsync();

        public SharingChoice Choice(Date? from = null) => new()
        {
            On = true, From = from ?? Day(2026, 11, 2), Categories = { new UsualFor { Id = Groceries.Id, ForBudgetId = BudgetScene.Joint } },
        };

        public async Task<SharedSpending> TurnOnAsync(SharingChoice? choice = null) =>
            await Api.SetSharingAsync(new() { Version = (await Api.GetSharingAsync()).Version, Choice = choice ?? Choice() });

        public async Task PayAsync()
        {
            await Scene.TransferAsync(Scene.Everyday, AlexCard, Day(2026, 12, 1), 180_00);
            await Scene.TransferAsync(Scene.Everyday, SamCard, Day(2026, 12, 2), 100_00);
        }
    }

    private async Task<Month> MonthAsync()
    {
        var scene = await BudgetScene.CreateAsync(fixture);
        var (envelope, groceries) = await scene.EnvelopeAsync(200_00, name: "Groceries");
        var samCard = scene.Home.NewAccount(AccountKind.CreditCard);
        samCard.Owners[0].PersonId = scene.Home.Sam.Id;
        var (alex, sam) = (await scene.Home.AddAsync(AccountKind.CreditCard), await scene.Home.AddAsync(samCard));
        var budgets = await scene.Api.ListBudgetsAsync();
        var month = new Month
        {
            Scene = scene, Envelope = envelope, Groceries = groceries, AlexCard = alex, SamCard = sam, SamEveryday = await scene.SamsAccountAsync(),
            Alex = budgets.Single(b => b.PersonId == scene.Home.Alex.Id).Id, Sam = budgets.Single(b => b.PersonId == scene.Home.Sam.Id).Id,
            Own = await scene.Home.SpendAsync(alex, Day(2026, 11, 12), -45_00, "Hobby shop"),
        };
        await scene.Home.SpendAsync(sam, Day(2026, 11, 13), -30_00, "Lunches");
        await scene.Home.SpendAsync(alex, Day(2026, 11, 10), -120_00, "Grocer", groceries.Id);
        month.Household.Add(await scene.Home.SpendAsync(alex, Day(2026, 11, 20), -60_00, "Family dinner"));
        month.Household.Add(await scene.Home.SpendAsync(sam, Day(2026, 11, 11), -80_00, "Fuel"));
        await month.Api.SetForAsync(new() { Ids = { month.Household.Select(t => t.Id) }, ForBudgetId = BudgetScene.Joint });
        return month;
    }

    /// <summary>The pages, for a third person who has no accounts.</summary>
    private async Task<HttpClient> BrowserAsync(Month month)
    {
        var subject = ProsperaFixture.NewSubject("Kim");
        using var api = await fixture.ApiClientAsync(month.Scene.Host, ProsperaRoles.Member, subject);
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        return await ProsperaFixture.PageClientAsync(month.Scene.Host, subject);
    }

    private static (long PaidBy, long PaidFor, long PaidBack, long Owed) With(BudgetPeriod period, string budget)
    {
        var between = period.Between.SingleOrDefault(b => b.BudgetId == budget) ?? new();
        return (between.PaidByCents, between.PaidForCents, between.PaidBackCents, between.OwedCents);
    }

    private static async Task<List<BudgetLine>> LinesAsync(Month month, string budget) =>
    [
        .. await month.Api.ListBudgetLinesAsync(new() { BudgetId = budget, View = BudgetView.Month, Date = Day(2026, 11, 15) }),
        .. await month.Api.ListBudgetLinesAsync(new() { BudgetId = budget, View = BudgetView.Month, Date = Day(2026, 12, 15) }),
    ];

    private static long Spending(IEnumerable<BudgetLine> lines) =>
        lines.Where(l => l.Kind is LineKind.Envelope or LineKind.NoEnvelope or LineKind.Unsorted).Sum(l => l.AmountCents);

    [Fact]
    public async Task Each_purchase_is_spent_once_by_whom_it_was_for_and_the_payment_pays_back()
    {
        await using var month = await MonthAsync();
        await month.PayAsync();
        await month.TurnOnAsync();

        var november = await month.Scene.MonthAsync(date: Day(2026, 11, 15));
        Assert.Equal(120_00, november.Envelopes.Single().SpentCents);
        Assert.Equal((140_00, 2), (november.UnsortedCents, november.UnsortedCount));
        Assert.Equal((180_00, 0, 0, -180_00), With(november, month.Alex));
        Assert.Equal((80_00, 0, 0, -80_00), With(november, month.Sam));

        var december = await month.Scene.MonthAsync(date: Day(2026, 12, 15));
        Assert.Equal((0, 0, -180_00, 0), With(december, month.Alex));
        Assert.Equal((0, 0, -80_00, 0), With(december, month.Sam));
        Assert.Equal(-20_00, december.ContributionsInActualCents);

        var alex = await month.Scene.MonthAsync(month.Alex, Day(2026, 11, 15));
        Assert.Equal((45_00, 1), (alex.UnsortedCents, alex.UnsortedCount));
        Assert.Equal((0, 180_00, 0, 180_00), With(alex, BudgetScene.Joint));
        var sam = await month.Scene.MonthAsync(month.Sam, Day(2026, 12, 15));
        Assert.Equal((0, 0, 80_00, 0), With(sam, BudgetScene.Joint));

        // What each budget's lines total is what its accounts changed by, and all the spending together is what was bought: 335.00.
        var (joint, alexs, sams) = (await LinesAsync(month, BudgetScene.Joint), await LinesAsync(month, month.Alex), await LinesAsync(month, month.Sam));
        Assert.Equal((-280_00, -45_00, -10_00), (joint.Sum(l => l.AmountCents), alexs.Sum(l => l.AmountCents), sams.Sum(l => l.AmountCents)));
        Assert.Equal((-260_00, -45_00, -30_00), (Spending(joint), Spending(alexs), Spending(sams)));
    }

    [Fact]
    public async Task Preview_says_what_turning_it_on_then_does_and_turning_it_off_undoes_it()
    {
        await using var month = await MonthAsync();
        await month.PayAsync();
        var before = await month.Scene.MonthAsync(date: Day(2026, 11, 15));

        var preview = await month.Api.PreviewSharingAsync(month.Choice(), Ct);

        long Change(string budget, LineKind kind) => preview.Changes.Where(c => c.BudgetId == budget && c.Kind == kind).Sum(c => c.AfterCents - c.BeforeCents);
        Assert.Equal((-120_00, -140_00, 260_00, -260_00, 260_00),
            (Change(BudgetScene.Joint, LineKind.Envelope), Change(BudgetScene.Joint, LineKind.Unsorted), Change(BudgetScene.Joint, LineKind.PaidBy),
                Change(BudgetScene.Joint, LineKind.PaidBack), Change(BudgetScene.Joint, LineKind.ContributionIn)));
        Assert.Equal((-180_00, 180_00), (Change(month.Alex, LineKind.PaidFor), Change(month.Alex, LineKind.PaidBack)));
        // Eight weeks of 200.00, to the end of this one, less the groceries.
        Assert.Equal((1600_00, 1480_00), (preview.Changes.Single(c => c.EnvelopeId == month.Envelope.Id).LeftBeforeCents, preview.Changes.Single(c => c.EnvelopeId == month.Envelope.Id).LeftAfterCents));
        Assert.Equal(before, await month.Scene.MonthAsync(date: Day(2026, 11, 15)));
        Assert.False((await month.Api.GetSharingAsync(Ct)).On);

        await month.TurnOnAsync();
        Assert.NotEqual(before, await month.Scene.MonthAsync(date: Day(2026, 11, 15)));
        await month.Api.SetSharingAsync(new() { Version = (await month.Api.GetSharingAsync(Ct)).Version, Choice = new() }, Ct);
        Assert.Equal(before, await month.Scene.MonthAsync(date: Day(2026, 11, 15)));
    }

    [Fact]
    public async Task What_is_owed_goes_by_month_and_by_person()
    {
        await using var month = await MonthAsync();
        await month.PayAsync();
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 18), 25_00, "Grocer refund", month.Groceries.Id);
        var sharing = await month.TurnOnAsync();

        Assert.Equal([(month.Alex, 0L), (month.Sam, -25_00L)], sharing.Owed.Select(o => (o.BudgetId, o.Cents)));
        Assert.Equal([(12, -25_00L, 0L, 80_00L, -25_00L), (11, 80_00L, 0L, 0L, 80_00L)],
            sharing.Owed[1].Months.Select(m => (m.Month.Month, m.BoughtCents, m.BoughtForCents, m.PaidBackCents, m.OwedCents)));
    }

    [Fact]
    public async Task What_was_owed_at_the_start_is_offered_from_the_newest_purchases()
    {
        await using var month = await MonthAsync();
        await month.PayAsync();
        var from = Day(2026, 11, 23);

        var preview = await month.Api.PreviewSharingAsync(month.Choice(from), Ct);
        Assert.Equal([(month.Alex, 180_00L), (month.Sam, 80_00L)], preview.Opening.Select(o => (o.BudgetId, o.Cents)).OrderBy(o => o.BudgetId == month.Sam));

        var choice = month.Choice(from);
        choice.Opening.Add(preview.Opening);
        await month.TurnOnAsync(choice);
        var december = await month.Scene.MonthAsync(date: Day(2026, 12, 15));
        Assert.Equal((0, 0, -180_00, 0), With(december, month.Alex));
        Assert.Equal(-20_00, december.ContributionsInActualCents);
    }

    [Fact]
    public async Task Safe_to_spend_counts_what_is_owed_and_not_the_payment_as_well()
    {
        await using var month = await MonthAsync();
        await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 11, 1), 1000_00, "Balance");
        var low = (await month.Scene.WeekAsync()).SafeToSpend.LowPointCents;
        await month.TurnOnAsync();

        var safe = (await month.Scene.WeekAsync()).SafeToSpend;
        Assert.Equal((1000_00, -260_00), (safe.CashCents, safe.OwedCents));
        Assert.Equal(low - 260_00, safe.LowPointCents);
        await month.Scene.ItemAsync("Card payment", RecurringKind.Transfer, month.Scene.Everyday, -200_00, Day(2026, 12, 28), other: month.AlexCard, last: Day(2026, 12, 28));

        // 180.00 of the 200.00 is owed already, so only 20.00 more goes.
        safe = (await month.Scene.WeekAsync()).SafeToSpend;
        Assert.Equal((low - 280_00, 180_00), (safe.LowPointCents, safe.Scheduled.Single().PaysBackCents));
    }

    [Fact]
    public async Task Money_in_and_out_gives_each_person_their_own_and_half_of_the_households()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();

        var alex = await month.Api.GetMoneyInOutAsync(2026, 11, month.Home.Alex.Id, Ct);
        var sam = await month.Api.GetMoneyInOutAsync(2026, 11, month.Home.Sam.Id, Ct);
        static long Out(GetMoneyInOutResponse month) => Math.Abs(month.Spending.Sum(s => s.AmountCents)) + Math.Abs(month.UncategorisedOutCents);
        // Half of 260.00, and 45.00 and 30.00 of their own.
        Assert.Equal((175_00, 160_00), (Out(alex), Out(sam)));
    }

    [Fact]
    public async Task Only_purchases_can_be_for_another_budget_and_a_tap_can_be_taken_back()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        var income = await month.Home.AddCategoryAsync(CategoryKind.Income);
        var pay = await month.Home.SpendAsync(month.Scene.AlexEveryday, Day(2026, 11, 14), 900_00, "Pay", income.Id);
        var moved = await month.Scene.TransferAsync(month.Scene.AlexEveryday, month.AlexCard, Day(2026, 11, 15), 45_00);

        var said = await month.Api.SetForAsync(new() { Ids = { month.Own.Id, pay.Id, moved.Outgoing.Id }, ForBudgetId = BudgetScene.Joint }, Ct);
        Assert.Equal((1, 2), (said.Count, said.LeftCount));
        var own = await month.Home.ReadAsync(month.Own);
        Assert.Equal((BudgetScene.Joint, BudgetScene.Joint, ForReason.Purchase), (own.ForBudgetId, own.CountsForBudgetId, own.ForReason));
        Assert.Contains(await month.Home.ChangesAsync(own.Id), c => c.Action == "for");

        await month.Api.SetForAsync(new() { Ids = { own.Id } }, Ct);
        own = await month.Home.ReadAsync(own);
        Assert.Equal(("", month.Alex, ForReason.Owner), (own.ForBudgetId, own.CountsForBudgetId, own.ForReason));
        Assert.Equal((ForReason.Category, ForReason.Purchase), ((await month.Home.TransactionsAsync(month.AlexCard)).Single(t => t.Description == "Grocer").ForReason, (await month.Home.ReadAsync(month.Household[0])).ForReason));
        await month.Home.PostRawAsync("/prospera/v1/transactions:setFor", new SetForRequest { Ids = { own.Id }, ForBudgetId = Guid.NewGuid().ToString() }).AssertRefusedAsync(StatusCode.InvalidArgument);
    }

    [Fact]
    public async Task A_part_of_a_split_purchase_can_be_the_households()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        var clothes = await month.Home.AddCategoryAsync();
        await month.Api.SplitTransactionAsync(new()
        {
            Id = month.Own.Id, Version = month.Own.Version,
            Parts = { new SplitPart { AmountCents = -15_00, CategoryId = clothes.Id }, new SplitPart { AmountCents = -30_00, CategoryId = clothes.Id } },
        }, Ct);

        await month.Api.SetForAsync(new() { Ids = { month.Own.Id }, Part = 2, ForBudgetId = BudgetScene.Joint }, Ct);

        Assert.Equal((210_00, 0, 0, -210_00), With(await month.Scene.MonthAsync(date: Day(2026, 11, 15)), month.Alex));
        Assert.Equal([month.Alex, BudgetScene.Joint], (await month.Home.ReadAsync(month.Own)).Parts.Select(p => p.CountsForBudgetId));
    }

    [Fact]
    public async Task A_card_that_is_usually_the_households_counts_there_unless_a_purchase_says_otherwise()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        await month.Api.SetUsualForAsync(new() { AccountId = month.AlexCard.Id, ForBudgetId = BudgetScene.Joint }, Ct);
        Assert.Equal(225_00, With(await month.Scene.MonthAsync(date: Day(2026, 11, 15)), month.Alex).PaidBy);

        await month.Api.SetForAsync(new() { Ids = { month.Own.Id }, ForBudgetId = month.Alex }, Ct);
        Assert.Equal(180_00, With(await month.Scene.MonthAsync(date: Day(2026, 11, 15)), month.Alex).PaidBy);
    }

    [Fact]
    public async Task Pages_turn_it_on_after_showing_what_changes_and_a_tap_says_whom_it_was_for()
    {
        await using var month = await MonthAsync();
        await month.PayAsync();
        using var browser = await BrowserAsync(month);
        Assert.Contains("href=\"/prospera/settle/start\"", await browser.ReadPageAsync("/prospera/settle"));
        var off = Pages.Words(await browser.ReadPageAsync("/prospera/settle/start"));
        Assert.Contains("Nothing changes until you have seen what would", off);
        Assert.Contains("$120.00 on your own accounts", off);
        Assert.DoesNotContain("aria-pressed", (await browser.ReadPageAsync("/prospera/transactions")).Split("<main")[1]);

        // Any day in the week of 23 November will do.
        var address = $"/prospera/settle/start?from=2026-11-25&category={month.Groceries.Id}&account-{month.AlexCard.Id}=";
        var preview = await browser.ReadPageAsync(address);
        Assert.Contains("What it changes", preview);
        Assert.Contains($"name=\"owed-{month.Alex}\" ", preview);
        Assert.Contains("value=\"180.00\"", preview);

        using var unread = await browser.SendFormAsync(address, "/prospera/settle/on", ($"owed-{month.Alex}", "lots"), ($"owed-{month.Sam}", "80"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unread.StatusCode);
        Assert.Contains("Enter an amount, such as 120.50.", await unread.ReadHtmlAsync());
        Assert.False((await month.Api.GetSharingAsync(Ct)).On);

        // Another amount than was worked out is shown with its figures first.
        using var shown = await browser.SendFormAsync(address, "/prospera/settle/on", ($"owed-{month.Alex}", "200"), ($"owed-{month.Sam}", "80"));
        Assert.False((await month.Api.GetSharingAsync(Ct)).On);
        using var on = await browser.SendAsync(Pages.FormRequest(await shown.Content.ReadAsStringAsync(Ct), "/prospera/settle/on", ($"owed-{month.Alex}", "200"), ($"owed-{month.Sam}", "80")), Ct);
        Assert.Equal("/prospera/settle", on.Headers.Location?.ToString());
        var settled = Pages.Words(await browser.ReadPageAsync("/prospera/settle"));
        Assert.Contains($"The household owes {month.Home.Alex.DisplayName} $20.00", settled);
        Assert.Contains($"{month.Home.Sam.DisplayName} and the household are square", settled);
        Assert.Contains($"The household owes {month.Home.Alex.DisplayName} $20.00", Pages.Words(await browser.ReadPageAsync("/prospera/overview")));
        Assert.Contains($"The household owes {month.Home.Alex.DisplayName} $20.00", Pages.Words(await browser.ReadPageAsync("/prospera/week/safe")));
        using var before = await browser.GetAsync("/prospera/settle?from=2026-11-25", Ct);
        Assert.EndsWith("/prospera/settle/start?from=2026-11-25", before.Headers.Location!.OriginalString);

        // One tap on the phone's list, and one that takes it back.
        var coffee = await month.Home.SpendAsync(month.AlexCard, Day(2026, 12, 20), -9_00, "Coffee");
        var tap = $"/prospera/transactions/{coffee.Id}/for";
        using var tapped = await browser.SendFormAsync("/prospera/transactions", tap, ("for_budget_id", BudgetScene.Joint));
        Assert.Equal(HttpStatusCode.Found, tapped.StatusCode);
        Assert.Equal(29_00, (await month.Api.GetSharingAsync(Ct)).Owed[0].Cents);
        using var again = await browser.SendFormAsync("/prospera/transactions", tap, ("for_budget_id", month.Alex));
        Assert.Equal(20_00, (await month.Api.GetSharingAsync(Ct)).Owed[0].Cents);

        // Several at once.
        var lunch = await month.Home.SpendAsync(month.AlexCard, Day(2026, 12, 21), -11_00, "Lunch");
        using var several = await browser.SendFormAsync("/prospera/transactions", "/prospera/transactions/categorise", ("ids", coffee.Id), ("ids", lunch.Id), ("category_id", ""), ("for_budget_id", BudgetScene.Joint));
        Assert.Contains("2 transactions now say whom they were for", Pages.Words(await browser.ReadPageAsync(several.Headers.Location!.ToString())));
        Assert.Equal(40_00, (await month.Api.GetSharingAsync(Ct)).Owed[0].Cents);

        var changes = Pages.Words(await browser.ReadPageAsync("/prospera/changes"));
        Assert.Contains("turned shared spending on from", changes);
        Assert.Contains("said a purchase was for the household", changes);
        var lines = Pages.Words(await browser.ReadPageAsync($"/prospera/week/transactions?budget={month.Home.Alex.Id}&view=month&kind=paid-for"));
        Assert.Contains("for Household", lines);
        Assert.Contains("No category", lines);
        Assert.DoesNotContain("Transfer out", lines);

        using var turnedOff = await browser.SendFormAsync("/prospera/settle/off", "/prospera/settle/off");
        Assert.False((await month.Api.GetSharingAsync(Ct)).On);
    }

    [Fact]
    public async Task What_a_category_is_for_is_set_and_removed_on_the_page()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(new() { On = true, From = Day(2026, 11, 2) });
        using var browser = await BrowserAsync(month);

        using var saved = await browser.SendFormAsync("/prospera/settle/usual", "/prospera/settle/category", ("category_id", month.Groceries.Id), ("for_budget_id", BudgetScene.Joint));
        Assert.Equal(260_00, (await month.Api.GetSharingAsync(Ct)).Owed.Sum(o => o.Cents));
        using var removed = await browser.SendFormAsync("/prospera/settle/usual", $"/prospera/settle/categories/{month.Groceries.Id}/clear");
        using var account = await browser.SendFormAsync("/prospera/settle/usual", $"/prospera/settle/accounts/{month.SamCard.Id}", ("for_budget_id", BudgetScene.Joint));
        Assert.Equal([60_00L, 110_00L, 0L], (await month.Api.GetSharingAsync(Ct)).Owed.Select(o => o.Cents));
    }

    [Fact]
    public async Task A_rule_says_whom_it_is_for_and_never_over_a_persons_word()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        var fun = await month.Home.AddCategoryAsync();
        await month.Api.SetForAsync(new() { Ids = { month.Own.Id }, ForBudgetId = month.Alex }, Ct);
        var other = await month.Home.SpendAsync(month.AlexCard, Day(2026, 11, 14), -5_00, "Hobby shop");
        await month.Api.CreateRuleAsync(new() { Text = "hobby", CategoryId = fun.Id, ForBudgetId = BudgetScene.Joint }, Ct);
        await month.Api.ApplyRulesAsync(Ct);

        Assert.Equal((month.Alex, ForReason.Purchase), ((await month.Home.ReadAsync(month.Own)).CountsForBudgetId, (await month.Home.ReadAsync(month.Own)).ForReason));
        Assert.Equal((BudgetScene.Joint, ForReason.Rule), ((await month.Home.ReadAsync(other)).CountsForBudgetId, (await month.Home.ReadAsync(other)).ForReason));
    }

    /// <summary>
    /// The forecast takes the thirteen full weeks from 21 September to 20 December. In them Alex's card takes $130.00 for the household and $26.00 of Alex's own,
    /// Sam's $65.00 and $39.00, and the joint account pays back the $130.00 and the $65.00. A week that is $15.00 for the household, $2.00 for Alex and $3.00 for Sam:
    /// $20.00 in all, of which Alex's part is $2.00 and half of $15.00.
    /// </summary>
    [Fact]
    public async Task The_forecast_counts_each_purchase_once_for_whom_it_was_for()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var samCard = scene.Home.NewAccount(AccountKind.CreditCard);
        samCard.Owners[0].PersonId = scene.Home.Sam.Id;
        var (alex, sam, samEveryday) = (await scene.Home.AddAsync(AccountKind.CreditCard), await scene.Home.AddAsync(samCard), await scene.SamsAccountAsync());
        foreach (var budget in await scene.Api.ListBudgetsAsync(Ct)) await scene.Api.UpdateBudgetAsync(new() { Id = budget.Id, StartWeek = Day(2026, 9, 21), Version = budget.Version }, Ct);
        await scene.Home.SpendAsync(alex, Day(2026, 10, 6), -26_00, "Hobby shop");
        await scene.Home.SpendAsync(sam, Day(2026, 10, 7), -39_00, "Lunches");
        var shared = new[] { await scene.Home.SpendAsync(alex, Day(2026, 10, 8), -130_00, "Grocer"), await scene.Home.SpendAsync(sam, Day(2026, 10, 9), -65_00, "Fuel") };
        await scene.TransferAsync(scene.Everyday, alex, Day(2026, 11, 3), 130_00);
        await scene.TransferAsync(scene.Everyday, sam, Day(2026, 11, 4), 65_00);
        // In the week that isn't over, so it counts in none of the thirteen and only says that they are all here.
        foreach (var account in new[] { scene.Everyday, scene.AlexEveryday, samEveryday }) await scene.Home.SpendAsync(account, Day(2026, 12, 21), -1_00, "Bank fee");
        await scene.Api.SetForAsync(new() { Ids = { shared.Select(t => t.Id) }, ForBudgetId = BudgetScene.Joint }, Ct);

        // Off, the joint account's payments to the cards are transfers that go on, and the cards' purchases are each person's.
        Assert.Equal((0, 12_00, 8_00, 15_00), await WeeklyAsync());
        // January's 31 days of $20.00, $12.00 and $8.00 a week, to within the cents that days are rounded by.
        await JanuaryIsAsync(88_57, 53_14, 35_43);

        await scene.Api.SetSharingAsync(new() { Version = (await scene.Api.GetSharingAsync(Ct)).Version, Choice = new() { On = true, From = Day(2026, 9, 21) } }, Ct);

        Assert.Equal((15_00, 2_00, 3_00, 0), await WeeklyAsync());
        // $20.00 again, now $9.50 of it Alex's and $10.50 Sam's.
        await JanuaryIsAsync(88_57, 42_07, 46_50);

        async Task<(long Joint, long Alex, long Sam, long Transfers)> WeeklyAsync()
        {
            var gaps = (await scene.Api.RunForecastAsync(new() { Years = 1 }, Ct)).Gaps;
            long Spending(string name) => gaps.Where(g => g.Kind == ForecastGapKind.SpendingFromHistory && g.Name == name).Sum(g => g.WeeklyCents);
            return (Spending("Joint"), Spending(scene.Home.Alex.DisplayName), Spending(scene.Home.Sam.DisplayName), gaps.Where(g => g.Kind == ForecastGapKind.TransfersFromHistory).Sum(g => g.WeeklyCents));
        }

        async Task JanuaryIsAsync(params long[] expected)
        {
            foreach (var (person, cents) in new[] { "", scene.Home.Alex.Id, scene.Home.Sam.Id }.Zip(expected))
            {
                var run = await scene.Api.RunForecastAsync(new() { Years = 1, PersonId = person }, Ct);
                Assert.InRange(Math.Abs(run.Points.Single(p => p.Date.Equals(Day(2027, 1, 31))).MoneyOutCents), cents - 3, cents + 3);
            }
        }
    }

    /// <summary>A payment that paid back what was owed, to a card that was closed since. It is known by the joint account's side alone, as it is when the card's own files end sooner.</summary>
    [Fact]
    public async Task The_forecast_answers_when_a_card_that_was_paid_back_is_closed()
    {
        await using var month = await MonthAsync();
        var paid = await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 12, 1), -60_00, "Card payment");
        // In the week that isn't over: it only says that the joint account's records go on, so that the payment's week is among those averaged.
        await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 12, 21), -1_00, "Bank fee");
        await month.Api.MarkTransferToAccountAsync(new() { TransactionId = paid.Id, AccountId = month.AlexCard.Id }, Ct);
        await month.TurnOnAsync();
        Assert.NotEmpty((await month.Api.RunForecastAsync(new() { Years = 1 }, Ct)).Points);

        // One can only be closed with nothing owed.
        var card = await month.Api.GetAccountAsync(month.AlexCard.Id, Ct);
        await month.Home.SpendAsync(card, Day(2026, 12, 23), -card.BalanceCents, "Balance settled");
        card = await month.Api.GetAccountAsync(card.Id, Ct);
        await month.Api.CloseAccountAsync(new() { Id = card.Id, ClosedOn = Day(2026, 12, 24), Version = card.Version }, Ct);

        var run = await month.Api.RunForecastAsync(new() { Years = 1 }, Ct);
        Assert.NotEmpty(run.Points);
        Assert.DoesNotContain(run.Gaps, g => g.AccountId == card.Id);
    }

    [Fact]
    public async Task Saying_whom_a_purchase_was_for_ends_what_is_remembered()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        var memory = month.Scene.Host.Services.GetRequiredService<HouseholdMemory>();
        using var browser = await BrowserAsync(month);
        Task<RunForecastResponse> AskAsync() => month.Api.RunForecastAsync(new() { Years = 1 }, Ct);
        await AskAsync();
        var worked = memory.WorkedOut;
        await AskAsync();
        Assert.Equal(worked, memory.WorkedOut);

        using var tapped = await browser.SendFormAsync("/prospera/transactions", $"/prospera/transactions/{month.Own.Id}/for", ("for_budget_id", BudgetScene.Joint));
        await AskAsync();
        Assert.Equal(worked + 1, memory.WorkedOut);
    }
}
