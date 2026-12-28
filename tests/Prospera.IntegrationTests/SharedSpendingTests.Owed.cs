using System.Net;
using Prospera.Contracts.V1;
using Prospera.Tests.Excel;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>What is owed in the cases where it went wrong before. Every figure expected here was worked out by hand.</summary>
public partial class SharedSpendingTests
{
    private static async Task<long> OwedToAsync(Month month, string person) => (await month.Api.GetSharingAsync(Ct)).Owed.Single(o => o.BudgetId == person && o.OtherBudgetId == BudgetScene.Joint).Cents;

    private static async Task<Transaction> MarkedAsync(Month month, Account account, Date date, long cents, Account other) =>
        (await month.Api.MarkTransferToAccountAsync(new() { TransactionId = (await month.Home.SpendAsync(account, date, cents, "Card payment")).Id, AccountId = other.Id }, Ct)).Transaction;

    /// <summary>
    /// The household owes Sam $80.00 and then $3,000.00 more. The joint account pays $2,000.00, which arrives as $1,500.00 and $500.00, so $1,080.00 is left.
    /// Later it pays $1,010.00 of which a $10.00 fee is kept on the way: $80.00 is left.
    /// </summary>
    [Fact]
    public async Task A_payment_marked_on_both_accounts_pays_back_once()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 14), -3000_00, "Holiday house", month.Groceries.Id);
        await MarkedAsync(month, month.Scene.Everyday, Day(2026, 12, 1), -2000_00, month.SamCard);
        await MarkedAsync(month, month.SamCard, Day(2026, 12, 2), 1500_00, month.Scene.Everyday);
        await MarkedAsync(month, month.SamCard, Day(2026, 12, 3), 500_00, month.Scene.Everyday);
        Assert.Equal(1080_00, await OwedToAsync(month, month.Sam));

        await MarkedAsync(month, month.Scene.Everyday, Day(2026, 12, 14), -1010_00, month.SamCard);
        await MarkedAsync(month, month.SamCard, Day(2026, 12, 15), 1000_00, month.Scene.Everyday);
        Assert.Equal(80_00, await OwedToAsync(month, month.Sam));

        // Each account's own transactions still total what it changed by, and what was paid back is the same from both.
        var (joint, sam) = (await LinesAsync(month, BudgetScene.Joint), await LinesAsync(month, month.Sam));
        Assert.Equal((-3000_00, 3000_00), (joint.Where(l => l.Kind == LineKind.PaidBack).Sum(l => l.AmountCents), sam.Where(l => l.Kind == LineKind.PaidBack).Sum(l => l.AmountCents)));
        Assert.Equal((-3010_00, -110_00), (joint.Sum(l => l.AmountCents), sam.Sum(l => l.AmountCents)));
        Assert.Equal(-3000_00, With(await month.Scene.MonthAsync(date: Day(2026, 12, 15)), month.Sam).PaidBack);

        // The page says what was put together, and doesn't say that a side is missing.
        var payments = await month.Api.ListJoinedPaymentsAsync(Ct);
        Assert.Equal([(1, 1, 10_00L), (1, 2, 0L)], payments.Select(p => (p.Left.Count, p.Arrived.Count, p.FeeCents)));
        using var browser = await BrowserAsync(month);
        var page = Pages.Words(await browser.ReadPageAsync("/prospera/transfers"));
        Assert.Contains("2 payments marked on both accounts", page);
        Assert.Contains("$10.00 of it a fee", page);
        Assert.DoesNotContain("in the other account", page);
        Assert.DoesNotContain("not in its records yet", page);
    }

    [Fact]
    public async Task Moving_the_start_works_out_what_was_owed_on_the_new_day()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        Assert.Equal((180_00, 80_00), (await OwedToAsync(month, month.Alex), await OwedToAsync(month, month.Sam)));

        // Everything was bought before 23 November and nothing was paid, so the same is owed whichever day it starts on.
        await month.TurnOnAsync(new() { On = true, From = Day(2026, 11, 23) });
        Assert.Equal((180_00, 80_00), (await OwedToAsync(month, month.Alex), await OwedToAsync(month, month.Sam)));
        await month.TurnOnAsync(new() { On = true, From = Day(2026, 11, 2) });
        Assert.Equal((180_00, 80_00), (await OwedToAsync(month, month.Alex), await OwedToAsync(month, month.Sam)));
    }

    /// <summary>
    /// With $95.00 saved for the start on 23 November, moving it to 9 November shows $0.00 worked out, since everything was bought from the 10th on. What is typed
    /// instead is shown with the figures it makes first, and saved the second time.
    /// </summary>
    [Fact]
    public async Task What_is_typed_for_the_first_day_is_shown_before_it_is_saved()
    {
        await using var month = await MonthAsync();
        var choice = month.Choice(Day(2026, 11, 23));
        choice.Opening.Add(new OwedAmount { BudgetId = month.Sam, Cents = 95_00 });
        await month.TurnOnAsync(choice);
        // $100.00 is paid to Sam, so what was owed decides how much of it pays back.
        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 14), 100_00);
        using var browser = await BrowserAsync(month);
        var address = "/prospera/settle/start?from=2026-11-09";
        Assert.Contains("$95.00 is saved for the start on 23 Nov 2026", Pages.Words(await browser.ReadPageAsync(address)));

        using var shown = await browser.SendFormAsync(address, "/prospera/settle/change", ($"owed-{month.Sam}", "95.00"));
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
        var page = await shown.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"name=\"shown-{month.Sam}\" value=\"95.00\"", page);
        Assert.Equal(23, (await month.Api.GetSharingAsync(Ct)).From.Day);

        // The preview has just what then happens.
        var wanted = new SharingChoice { On = true, From = Day(2026, 11, 9), Opening = { new OwedAmount { BudgetId = month.Sam, Cents = 95_00 } } };
        var preview = await month.Api.PreviewSharingAsync(new(wanted), Ct);
        using var saved = await browser.SendAsync(Pages.FormRequest(page, "/prospera/settle/change", ($"owed-{month.Sam}", "95.00")), Ct);
        Assert.Equal("/prospera/settle", saved.Headers.Location?.ToString());
        Assert.Equal(75_00, await OwedToAsync(month, month.Sam));
        Assert.Single((await month.Api.GetSharingAsync(Ct)).Categories);
        Assert.Empty((await month.Api.PreviewSharingAsync(new(wanted), Ct)).Changes);
        Assert.NotEmpty(preview.Changes);
    }

    /// <summary>$1,240.00 goes from the joint account to one in no budget, and from there to Sam's card.</summary>
    [Fact]
    public async Task An_account_that_passes_money_between_budgets_is_warned_of_first()
    {
        await using var month = await MonthAsync();
        var holding = await month.Home.AddAsync(month.Home.NewJointAccount(AccountKind.Savings));
        await month.Scene.TransferAsync(month.Scene.Everyday, holding, Day(2026, 12, 1), 1240_00);
        var preview = await month.Api.PreviewSharingAsync(month.Choice(), Ct);
        Assert.Empty(preview.Passing);
        await month.Scene.TransferAsync(holding, month.SamCard, Day(2026, 12, 2), 1240_00);

        preview = await month.Api.PreviewSharingAsync(month.Choice(), Ct);

        Assert.Equal((holding.Id, 1240_00, 1240_00), (preview.Passing.Single().AccountId, preview.Passing.Single().InCents, preview.Passing.Single().OutCents));
        using var browser = await BrowserAsync(month);
        var page = await browser.ReadPageAsync("/prospera/settle/start?from=2026-11-02");
        Assert.Contains($"href=\"/prospera/week/settings/accounts/{holding.Id}\"", page);
        Assert.Contains($"{holding.Name} is in no budget, and passes money from one budget to another: $1,240.00", Pages.Words(page));
    }

    /// <summary>$100.00 tapped Household, then split into $60.00 of groceries, which are the household's, and $40.00 of hobbies, which are nobody's in particular.</summary>
    [Fact]
    public async Task A_part_that_goes_by_its_category_isnt_kept_by_what_was_said_of_the_whole()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        var hobbies = await month.Home.AddCategoryAsync();
        var bought = await month.Home.SpendAsync(month.AlexCard, Day(2026, 11, 24), -100_00, "Department store");
        await month.Api.SetForAsync(new() { Ids = { bought.Id }, ForBudgetId = BudgetScene.Joint }, Ct);
        Assert.Equal(280_00, await OwedToAsync(month, month.Alex));

        // The form starts with what was tapped in every part.
        using var browser = await BrowserAsync(month);
        var form = await browser.ReadPageAsync($"/prospera/transactions/{bought.Id}/split");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(form[..form.IndexOf("Part 3", StringComparison.Ordinal)], "<option value=\"" + BudgetScene.Joint + "\" selected"));

        using var saved = await browser.SendFormAsync($"/prospera/transactions/{bought.Id}/split", $"/prospera/transactions/{bought.Id}/split",
            ("parts[0].amount_cents", "60"), ("parts[0].category_id", month.Groceries.Id), ("parts[0].for_budget_id", BudgetScene.Joint),
            ("parts[1].amount_cents", "40"), ("parts[1].category_id", hobbies.Id), ("parts[1].for_budget_id", ""));
        Assert.Equal(HttpStatusCode.Found, saved.StatusCode);
        Assert.Equal([BudgetScene.Joint, month.Alex], (await month.Home.ReadAsync(bought)).Parts.Select(p => p.CountsForBudgetId));
        Assert.Equal(240_00, await OwedToAsync(month, month.Alex));

        // Saying it of the whole again says it of each part, and one part can still be changed.
        await month.Api.SetForAsync(new() { Ids = { bought.Id }, ForBudgetId = BudgetScene.Joint }, Ct);
        await month.Api.SetForAsync(new() { Ids = { bought.Id }, Part = 2 }, Ct);
        Assert.Equal([BudgetScene.Joint, ""], (await month.Home.ReadAsync(bought)).Parts.Select(p => p.ForBudgetId));
        Assert.Equal(240_00, await OwedToAsync(month, month.Alex));
    }

    /// <summary>Sam's card is usually the household's. $1,000.00 is bought on it, and Sam pays it from savings that are in no budget.</summary>
    [Fact]
    public async Task Paying_a_household_card_from_ones_own_savings_leaves_what_is_owed()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        await month.Api.SetForAsync(new() { Ids = { month.Household[1].Id }, ForBudgetId = month.Sam }, Ct);
        var lunches = (await month.Home.TransactionsAsync(month.SamCard)).Single(t => t.Description == "Lunches");
        await month.Api.SetForAsync(new() { Ids = { lunches.Id }, ForBudgetId = month.Sam }, Ct);
        await month.Api.SetUsualForAsync(new() { AccountId = month.SamCard.Id, ForBudgetId = BudgetScene.Joint }, Ct);
        var before = Spending(await LinesAsync(month, BudgetScene.Joint));
        await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 1), -1000_00, "Fridge");
        var own = month.Home.NewAccount(AccountKind.Savings);
        own.Owners[0].PersonId = month.Home.Sam.Id;
        var savings = await month.Home.AddAsync(own);

        await month.Scene.TransferAsync(savings, month.SamCard, Day(2026, 12, 14), 1000_00);

        Assert.Equal(1000_00, await OwedToAsync(month, month.Sam));
        Assert.Equal(-1000_00, Spending(await LinesAsync(month, BudgetScene.Joint)) - before);
        Assert.Equal(1000_00 - 110_00, Spending(await LinesAsync(month, month.Sam)));

        // The household's own savings paying it does pay Sam back.
        var ours = await month.Home.AddAsync(month.Home.NewJointAccount(AccountKind.Savings));
        await month.Scene.TransferAsync(ours, month.SamCard, Day(2026, 12, 15), 400_00);
        Assert.Equal(600_00, await OwedToAsync(month, month.Sam));
    }

    /// <summary>Sam's card holds $30.00 of Sam's own and, older, $80.00 for the household, and $80.00 for it left the joint account before the start and arrives after.</summary>
    [Fact]
    public async Task A_payment_on_its_way_at_the_start_isnt_owed()
    {
        await using var month = await MonthAsync();
        var (left, arrived) = (await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 11, 20), -80_00, "Card payment"), await month.Home.SpendAsync(month.SamCard, Day(2026, 11, 23), 80_00, "Payment received"));
        await month.Api.LinkTransferAsync(new() { OutId = left.Id, InId = arrived.Id }, Ct);

        var preview = await month.Api.PreviewSharingAsync(month.Choice(Day(2026, 11, 23)), Ct);

        Assert.Equal(0, preview.Opening.Single(o => o.BudgetId == month.Sam).Cents);
        Assert.Equal(180_00, preview.Opening.Single(o => o.BudgetId == month.Alex).Cents);
    }

    /// <summary>
    /// $200.00 of groceries a week go on Sam's card, and $1,000.00 is to be paid to it on 14 January, the twentieth day after today. By then $571.42 of groceries
    /// will be on it, taken off already with the envelope, so only the other $428.58 is taken off as well.
    /// </summary>
    [Fact]
    public async Task A_planned_card_payment_first_pays_back_what_the_envelopes_will_put_on_the_card()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        foreach (var monday in new[] { Day(2026, 11, 23), Day(2026, 11, 30), Day(2026, 12, 7), Day(2026, 12, 14) }) await month.Home.SpendAsync(month.SamCard, monday, -200_00, "Grocer", month.Groceries.Id);
        await month.Scene.TransferAsync(month.Scene.Everyday, month.AlexCard, Day(2026, 12, 21), 180_00);
        await month.Scene.TransferAsync(month.Scene.Everyday, month.SamCard, Day(2026, 12, 21), 880_00);
        var low = (await month.Scene.WeekAsync()).SafeToSpend.LowPointCents;

        await month.Scene.ItemAsync("Card payment", RecurringKind.Transfer, month.Scene.Everyday, -1000_00, Day(2027, 1, 14), other: month.SamCard, last: Day(2027, 1, 14));

        var safe = (await month.Scene.WeekAsync()).SafeToSpend;
        Assert.Equal((low - 428_58, 0, 571_42), (safe.LowPointCents, safe.Scheduled.Single().PaysBackCents, safe.Scheduled.Single().ExpectedBackCents));
        // Sam's own figure doesn't count on what only pays Sam back: the most in a week, $200.00, for the same twenty days, rounded up.
        Assert.Equal(571_43, (await month.Scene.WeekAsync(month.Sam)).SafeToSpend.Scheduled.Single().ExpectedBackCents);
        using var browser = await BrowserAsync(month);
        Assert.Contains("$571.42 of Card payment on 14 Jan should pay back what your envelopes put on", Pages.Words(await browser.ReadPageAsync("/prospera/week/safe")));
    }

    [Fact]
    public async Task Without_four_weeks_to_go_by_all_of_a_planned_card_payment_is_taken_off_and_the_page_says_so()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync(month.Choice(Day(2026, 12, 7)));
        var before = (await month.Scene.WeekAsync()).SafeToSpend;
        await month.Scene.ItemAsync("Card payment", RecurringKind.Transfer, month.Scene.Everyday, -1000_00, Day(2027, 1, 14), other: month.SamCard, last: Day(2027, 1, 14));

        // $80.00 of it is owed already.
        Assert.Equal(before.LowPointCents - 920_00, (await month.Scene.WeekAsync()).SafeToSpend.LowPointCents);
        using var browser = await BrowserAsync(month);
        Assert.Contains("this may be too low", Pages.Words(await browser.ReadPageAsync("/prospera/week/safe")));
    }

    [Fact]
    public async Task Unticking_a_category_that_was_kept_takes_it_off()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        await month.Api.SetSharingAsync(new() { Version = (await month.Api.GetSharingAsync(Ct)).Version, Choice = new() }, Ct);
        using var browser = await BrowserAsync(month);

        // The first look has it ticked. Then it is sent without.
        Assert.Contains($"value=\"{month.Groceries.Id}\"", await browser.ReadPageAsync("/prospera/settle/start"));
        var address = $"/prospera/settle/start?from=2026-11-02&offered={month.Groceries.Id}";
        using var on = await browser.SendFormAsync(address, "/prospera/settle/on");

        Assert.Equal(HttpStatusCode.Found, on.StatusCode);
        Assert.Empty((await month.Api.GetSharingAsync(Ct)).Categories);
    }

    [Fact]
    public async Task The_settling_up_sheet_has_what_was_owed_at_the_start()
    {
        await using var month = await MonthAsync();
        var choice = month.Choice(Day(2026, 11, 23));
        choice.Opening.Add(new OwedAmount { BudgetId = month.Alex, Cents = 95_00 });
        await month.TurnOnAsync(choice);
        using var browser = await BrowserAsync(month);

        var file = new ExcelFile(await browser.GetByteArrayAsync("/prospera/export/settle", Ct));

        Assert.Contains(file["Settling up"].Rows, r => r["Month"].Text == "At the start" && r["Owed"].Cents == 95_00);
    }

    /// <summary>It leaves the joint account on 30 November and reaches Sam's card on 1 December.</summary>
    [Fact]
    public async Task What_was_paid_back_leads_to_a_month_it_is_in()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        var (left, arrived) = (await month.Home.SpendAsync(month.Scene.Everyday, Day(2026, 11, 30), -80_00, "Card payment"), await month.Home.SpendAsync(month.SamCard, Day(2026, 12, 1), 80_00, "Payment received"));
        await month.Api.LinkTransferAsync(new() { OutId = left.Id, InId = arrived.Id }, Ct);
        using var browser = await BrowserAsync(month);

        var page = await browser.ReadPageAsync("/prospera/settle/months");

        var links = System.Text.RegularExpressions.Regex.Matches(page, "href=\"(/prospera/week/transactions[^\"]*kind=paid-back[^\"]*)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
        Assert.NotEmpty(links);
        foreach (var link in links) Assert.Contains("$80.00", Pages.Words(await browser.ReadPageAsync(link)));
    }

    [Fact]
    public async Task A_tap_on_a_page_from_before_a_split_changes_nothing()
    {
        await using var month = await MonthAsync();
        await month.TurnOnAsync();
        using var browser = await BrowserAsync(month);
        var opened = await browser.ReadPageAsync("/prospera/transactions");
        await month.Api.SplitTransactionAsync(new()
        {
            Id = month.Own.Id, Version = (await month.Home.ReadAsync(month.Own)).Version,
            Parts = { new SplitPart { AmountCents = -15_00, CategoryId = month.Groceries.Id, ForBudgetId = month.Alex }, new SplitPart { AmountCents = -30_00, CategoryId = month.Groceries.Id, ForBudgetId = BudgetScene.Joint } },
        }, Ct);

        using var tapped = await browser.SendAsync(Pages.FormRequest(opened, $"/prospera/transactions/{month.Own.Id}/for", ("for_budget_id", BudgetScene.Joint)), Ct);
        Assert.Equal(HttpStatusCode.Conflict, tapped.StatusCode);
        // Nor does ticking it with others.
        var pick = System.Text.RegularExpressions.Regex.Match(opened, $"name=\"ids\" value=\"({month.Own.Id}:[0-9]+)\"").Groups[1].Value;
        using var ticked = await browser.SendAsync(Pages.FormRequest(opened, "/prospera/transactions/categorise", ("ids", pick), ("category_id", ""), ("for_budget_id", BudgetScene.Joint)), Ct);
        Assert.Equal(HttpStatusCode.Conflict, ticked.StatusCode);
        Assert.Equal([month.Alex, BudgetScene.Joint], (await month.Home.ReadAsync(month.Own)).Parts.Select(p => p.ForBudgetId));
    }

    /// <summary>
    /// A month and more of invented days, the same each time: purchases, refunds, splits, pays and transfers of every form on every account. Each cent is the
    /// spending or the income of one budget, and each budget's figures and what it is owed add up to what its accounts changed by.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Every_cent_of_a_random_month_is_in_one_budget_and_it_all_adds_up(int seed)
    {
        await using var month = await MonthAsync();
        await month.Api.SetUsualForAsync(new() { AccountId = month.SamCard.Id, ForBudgetId = BudgetScene.Joint }, Ct);
        await month.TurnOnAsync();
        var random = new Random(seed);
        var (scene, home) = (month.Scene, month.Home);
        var (salary, fun) = (await home.AddCategoryAsync(CategoryKind.Income), await home.AddCategoryAsync());
        var samsOwn = home.NewAccount(AccountKind.Savings);
        samsOwn.Owners[0].PersonId = home.Sam.Id;
        var alexsOwn = await home.AddAsync(AccountKind.Savings);
        Account[] outside = [await home.AddAsync(samsOwn), await home.AddAsync(home.NewJointAccount(AccountKind.Savings))];
        var accounts = new Dictionary<Account, string>
        {
            [scene.Everyday] = BudgetScene.Joint, [scene.Card] = BudgetScene.Joint, [scene.AlexEveryday] = month.Alex, [month.AlexCard] = month.Alex, [month.SamEveryday] = month.Sam, [month.SamCard] = month.Sam,
        };
        Account Any() => accounts.Keys.ElementAt(random.Next(accounts.Count));
        string AnyBudget() => new[] { "", BudgetScene.Joint, month.Alex, month.Sam }[random.Next(4)];
        var kept = 0L;
        for (var i = 0; i < 45; i++)
        {
            var at = new DateOnly(2026, 11, 2).AddDays(random.Next(42));
            Date On(int later) => Day(at.AddDays(later).Year, at.AddDays(later).Month, at.AddDays(later).Day);
            var (account, cents) = (Any(), (long)random.Next(1_00, 400_00));
            switch (random.Next(14))
            {
                case 0:
                    await home.SpendAsync(account, On(0), cents, "Pay", salary.Id);
                    break;
                case 1:
                    await home.SpendAsync(account, On(0), cents, "Refund", month.Groceries.Id);
                    break;
                case 2:
                    var split = await home.SpendAsync(account, On(0), -cents, "Department store");
                    await month.Api.SplitTransactionAsync(new()
                    {
                        Id = split.Id, Version = split.Version,
                        Parts = { new SplitPart { AmountCents = -40, CategoryId = fun.Id, ForBudgetId = AnyBudget() }, new SplitPart { AmountCents = 40 - cents, CategoryId = month.Groceries.Id, ForBudgetId = AnyBudget() } },
                    }, Ct);
                    break;
                case 3 or 4:
                    var (from, to) = (account, Any());
                    if (from == to) break;
                    var (sent, got) = (await home.SpendAsync(from, On(0), -cents, "Transfer out"), await home.SpendAsync(to, On(random.Next(3)), cents, "Transfer in"));
                    if (sent.TransferAccountId.Length == 0 && got.TransferAccountId.Length == 0 && (await home.ReadAsync(sent)).TransferAccountId.Length == 0) await month.Api.LinkTransferAsync(new() { OutId = sent.Id, InId = got.Id }, Ct);
                    break;
                case 5:
                    var other = outside[random.Next(2)];
                    var (paid, landed) = random.Next(2) == 0 ? (account, other) : (other, account);
                    await scene.TransferAsync(paid, landed, On(0), cents);
                    break;
                case 6:
                    var end = Any();
                    if (end == account) break;
                    // One payment that arrives in two.
                    await MarkedAsync(month, account, On(0), -cents, end);
                    await MarkedAsync(month, end, On(1), cents - 37, account);
                    await MarkedAsync(month, end, On(2), 37, account);
                    break;
                case 7:
                    // The same amount twice, a week apart and four days late, or once with a fee kept on the way.
                    var (sender, reached) = (scene.Everyday, random.Next(2) == 0 ? month.SamCard : month.AlexCard);
                    var weekly = random.Next(2) == 0;
                    if (!weekly) kept += cents / 40;
                    foreach (var later in weekly ? new[] { 0, 7 } : [0]) await MarkedApartAsync(month, sender, On(later), -cents, reached);
                    foreach (var later in weekly ? new[] { 4, 11 } : [4]) await MarkedApartAsync(month, reached, On(later), weekly ? cents : cents - (cents / 40), sender);
                    break;
                case 8:
                    // One payment for two people's cards.
                    await MarkedApartAsync(month, scene.Everyday, On(0), -cents, month.SamCard);
                    await MarkedApartAsync(month, month.SamCard, On(3), cents - 50, scene.Everyday);
                    await MarkedApartAsync(month, month.AlexCard, On(2), 50, scene.Everyday);
                    break;
                case 9:
                    // Alex's savings pay Sam's card, which is the household's.
                    await scene.TransferAsync(alexsOwn, month.SamCard, On(0), cents);
                    break;
                default:
                    var bought = await home.SpendAsync(account, On(0), -cents, "Shop", random.Next(3) switch { 0 => month.Groceries.Id, 1 => fun.Id, _ => "" });
                    if (random.Next(2) == 0) await month.Api.SetForAsync(new() { Ids = { bought.Id }, ForBudgetId = AnyBudget() }, Ct);
                    break;
            }
        }

        // Two payments leave on Friday 27 November, one of them on the card by the 28th. Each settles something from before the 30th and something of that day.
        foreach (var (arrives, before, after) in new[] { (Day(2026, 11, 30), 97_31L, 41_07L), (Day(2026, 11, 28), 63_19L, 28_53L) })
        {
            var (one, two) = (await home.SpendAsync(month.AlexCard, Day(2026, 11, 25), -before, "Hardware"), await home.SpendAsync(month.AlexCard, Day(2026, 11, 30), -after, "Garden"));
            var (sent, got) = (await home.SpendAsync(scene.Everyday, Day(2026, 11, 27), -before - after, "Out"), await home.SpendAsync(month.AlexCard, arrives, before + after, "In"));
            await month.Api.LinkTransferAsync(new() { OutId = sent.Id, InId = got.Id }, Ct);
            await SettleAsync(month, got, one, two);
        }

        // What is owed now is the same wherever it starts, there and back again.
        var asItWas = await OwedNowAsync();
        foreach (var monday in new[] { Day(2026, 11, 30), Day(2026, 12, 7), Day(2026, 11, 2) })
        {
            await month.TurnOnAsync(new() { On = true, From = monday });
            Assert.Equal(asItWas, await OwedNowAsync());
        }

        async Task<List<(string, string, long)>> OwedNowAsync() => [.. (await month.Api.GetSharingAsync(Ct)).Owed.Select(o => (o.BudgetId, o.OtherBudgetId, o.Cents)).Order()];

        var sharing = await month.Api.GetSharingAsync(Ct);
        var lines = new Dictionary<string, List<BudgetLine>>();
        foreach (var budget in new[] { BudgetScene.Joint, month.Alex, month.Sam }) lines[budget] = await LinesAsync(month, budget);
        LineKind[] own = [LineKind.Envelope, LineKind.NoEnvelope, LineKind.Unsorted, LineKind.Income], contributed = [LineKind.ContributionIn, LineKind.ContributionOut];
        var inBudgets = accounts.Keys.Select(a => a.Id).ToHashSet();
        var all = new List<Transaction>();
        foreach (var account in accounts.Keys) all.AddRange(await home.TransactionsAsync(account));

        // Once each: what it was spent on or came in as.
        var counted = lines.Values.SelectMany(l => l).Where(l => own.Contains(l.Kind)).ToLookup(l => (l.TransactionId, l.Part));
        Assert.All(counted, one => Assert.Single(one));
        var whole = counted.SelectMany(l => l).ToLookup(l => l.TransactionId, l => l.AmountCents);
        Assert.All(all, t => Assert.Equal(inBudgets.Contains(t.TransferAccountId) ? 0 : t.AmountCents, whole[t.Id].Sum()));

        foreach (var (budget, its) in lines)
        {
            var changed = all.Where(t => accounts.Single(a => a.Key.Id == t.AccountId).Value == budget).Sum(t => t.AmountCents);
            Assert.Equal(changed, its.Sum(l => l.AmountCents));
            var owedTo = sharing.Owed.Sum(o => o.BudgetId == budget ? o.Cents : o.OtherBudgetId == budget ? -o.Cents : 0);
            Assert.Equal(changed + owedTo, its.Where(l => own.Contains(l.Kind) || contributed.Contains(l.Kind)).Sum(l => l.AmountCents));
        }

        // Between them the contributions are nothing but the fees, which left one budget and reached none.
        Assert.Equal(-kept, lines.Values.SelectMany(l => l).Where(l => contributed.Contains(l.Kind)).Sum(l => l.AmountCents));
        // The budgets' spending is what all the accounts changed by, apart from them.
        Assert.Equal(all.Sum(t => t.AmountCents) + kept, whole.SelectMany(l => l).Sum());

        // Payments whose every side is marked pay back no more than what left the paying accounts, and no more than arrived with the fees.
        var transfers = all.Where(t => inBudgets.Contains(t.TransferAccountId)).ToList();
        var paidBack = lines.Values.SelectMany(l => l).Where(l => l.Kind == LineKind.PaidBack).ToList();
        Assert.True(-paidBack.Where(l => l.AmountCents < 0).Sum(l => l.AmountCents) <= -transfers.Where(t => t.AmountCents < 0).Sum(t => t.AmountCents));
        Assert.True(paidBack.Where(l => l.AmountCents > 0).Sum(l => l.AmountCents) <= transfers.Where(t => t.AmountCents > 0).Sum(t => t.AmountCents));
        foreach (var (budget, other) in new[] { (BudgetScene.Joint, month.Sam), (BudgetScene.Joint, month.Alex), (month.Alex, month.Sam) })
        {
            Assert.Equal(0, lines[budget].Where(l => l.Kind == LineKind.PaidBack && l.OtherBudgetId == other).Sum(l => l.AmountCents)
                + lines[other].Where(l => l.Kind == LineKind.PaidBack && l.OtherBudgetId == budget).Sum(l => l.AmountCents));
        }
    }
}
