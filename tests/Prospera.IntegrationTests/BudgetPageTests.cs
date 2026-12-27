using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>The budget pages: the week and the month, an envelope, the transactions behind a figure, and the settings.</summary>
[Collection(ProsperaCollection.Name)]
public sealed partial class BudgetPageTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private BudgetScene scene = null!;
    private HttpClient browser = null!;
    private Person kim = null!;

    public async ValueTask InitializeAsync()
    {
        scene = await BudgetScene.CreateAsync(fixture);
        var subject = ProsperaFixture.NewSubject("Kim");
        using var api = await fixture.ApiClientAsync(scene.Host, ProsperaRoles.Member, subject);
        kim = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Kim" });
        browser = await ProsperaFixture.PageClientAsync(scene.Host, subject);
    }

    public async ValueTask DisposeAsync()
    {
        browser.Dispose();
        await scene.DisposeAsync();
    }

    [Fact]
    public async Task Week_page_figures_match_the_api()
    {
        await scene.WorkedExampleAsync();

        var page = await browser.ReadPageAsync("/prospera/week");

        Assert.Contains("This week. ", page);
        Assert.Contains("21 to 27 Dec", page);
        Assert.Contains("Today, day 5 of 7", page);
        // The design's worked example, to the cent.
        Assert.Contains("Groceries $20.65 left Spent $236.80 of $257.45", Words(page));
        Assert.Contains("Eating out $3.25 left Spent $142.60 of $145.85", Words(page));
        Assert.Contains("This week's budget $280.00 Carried in $27.45 Moved to Eating out −$50.00 Spent −$236.80 Left $20.65", await OwnAsync(page, "Groceries"));
        Assert.Contains("This week's budget $90.00 Carried in $5.85 Moved in from Groceries $50.00 Spent −$142.60 Left $3.25", await OwnAsync(page, "Eating out"));
        await AssertFiguresAsync(page, "/prospera/week/plan", await scene.WeekAsync());
    }

    [Fact]
    public async Task Month_page_figures_match_the_api_and_say_how_they_differ_from_the_week()
    {
        await scene.WorkedExampleAsync();

        var page = await browser.ReadPageAsync("/prospera/week?view=month");

        Assert.Contains("Today, day 25 of 31", page);
        Assert.Contains("This month. ", page);
        var plan = await browser.ReadPageAsync("/prospera/week/plan?view=month");
        Assert.Contains("21 to 27 Dec, so far $370.00 $379.40 28 to 31 Dec $211.42 $0.00", Words(plan));
        Assert.Contains("It is $326.78 more than the week view, which is the budget for 28 Dec to 31 Dec.", plan);
        await AssertFiguresAsync(page, "/prospera/week/plan?view=month", await scene.MonthAsync());
    }

    [Fact]
    public async Task What_is_safe_to_spend_shows_with_its_working()
    {
        await scene.WorkedExampleWithBillsAsync();

        // The design's worked example, to the cent, in both views.
        foreach (var view in new[] { "", "?view=month" })
        {
            var week = Words(await browser.ReadPageAsync("/prospera/week" + view));
            Assert.Contains("$642.46 safe to spend until Thu 31 Dec", week);
            Assert.Contains("Next: Internet $89.00 on 12 Jan, Home insurance $2,150.00 on 14 Jan", Words(await browser.ReadPageAsync(EnvelopeLinks().Matches(await browser.ReadPageAsync("/prospera/week" + view)).Single(m => m.Groups[2].Value == "Bills").Groups[1].Value)));
            Assert.Contains("Short by $364.41 for Home insurance on 14 Jan", week);
            Assert.Contains("Not given a job $1,547.34 a week", week);
            var words = Words(await browser.ReadPageAsync("/prospera/week/safe" + view));
            Assert.Contains("Safe to spend until Thursday 31 December $642.46 That leaves enough for everything due, and for your weekly envelopes, up to 28 January.", words);
            Assert.Contains("Lowest point, 13 Jan $1,442.46 Held for Holidays −$800.00 Safe to spend $642.46 Left in envelopes this week $23.90", words);
            Assert.Contains("Your envelopes are the tighter limit this week: $23.90 left in Groceries and Eating out.", words);
            words = Words(await browser.ReadPageAsync("/prospera/week/plan" + view));
            Assert.Contains("Contributions in, as a weekly amount $2,119.23 Envelopes this week −$571.89 Not given a job $1,547.34 a week", words);
            Assert.Contains("Health insurance and Home loan are due but in no envelope, so not counted here.", words);
        }

        var page = await browser.ReadPageAsync("/prospera/week");
        Assert.Contains("28 Dec Health insurance Bill, in no envelope −$368.00", Words(page));
        Assert.Contains("No pay or contribution is due this week. The next is on Thursday 31 December.", Words(await browser.ReadPageAsync("/prospera/week/plan")));
        Assert.Contains("href=\"/prospera/recurring\"", page);
        Assert.Contains("Contributions in $2,300.00 $0.00", Words(await browser.ReadPageAsync("/prospera/week/plan?view=month")));
        Assert.DoesNotContain("afe to spend", await browser.ReadPageAsync("/prospera/week?date=2026-12-16"));
        Assert.DoesNotContain("$642.46", await browser.ReadPageAsync("/prospera/week/safe?date=2026-12-16"));

        // The overview leads with the budget: the same figure, envelopes and shortfall, before net worth.
        var overview = Words(await browser.ReadPageAsync("/prospera/overview"));
        Assert.Contains("$642.46 safe to spend in the joint budget until Thu 31 Dec", overview);
        Assert.Contains("will be short by $364.41 For Home insurance on 14 Jan", overview);
        Assert.Contains("28 Dec Health insurance Bill −$368.00 Due", overview);
        var (joint, groceries, worth) = (overview.IndexOf("$642.46 safe to spend", StringComparison.Ordinal), overview.IndexOf("Groceries", StringComparison.Ordinal), overview.IndexOf("Net worth", StringComparison.Ordinal));
        Assert.True(joint < groceries && groceries < worth, $"{joint}, {groceries}, {worth}");
    }

    [Fact]
    public async Task What_can_be_spent_is_only_called_safe_once_a_pay_is_known()
    {
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 1), 500000);

        // Nothing is set up: money in the bank isn't safe to spend.
        var page = await browser.ReadPageAsync("/prospera/week");
        Assert.Contains("$5,000.00 is in these accounts. Add your pay, bills and envelopes to see what is safe to spend.", Words(page));
        Assert.DoesNotContain("safe to spend until", Words(page));
        Assert.Contains("No regular pay is known", page);
        Assert.Contains("No regular pay or contribution is known", await browser.ReadPageAsync("/prospera/week/plan"));
        Assert.Contains("$5,000.00 in the joint accounts. Add a pay, bills and envelopes to see what is safe to spend.", Words(await browser.ReadPageAsync("/prospera/overview")));

        await scene.EnvelopeAsync(10000, name: "Food shop");
        page = await browser.ReadPageAsync("/prospera/week/safe");
        Assert.Contains("spare over the next five weeks", Words(await browser.ReadPageAsync("/prospera/week")));
        Assert.Contains("Spare over the next five weeks</h2>", page);
        Assert.Contains("No pay is entered for the next five weeks, so this counts only what is in the accounts now, less everything due and your envelopes to 28 January.", page);
        Assert.DoesNotContain("Safe to spend until", page);
        Assert.Contains("spare in the joint budget over five weeks, with no pay entered", await browser.ReadPageAsync("/prospera/overview"));

        // With a pay it is safe to spend, and says that no bill is counted.
        var pay = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        await scene.ItemAsync("wages", RecurringKind.Income, scene.Everyday, 100000, Day(2026, 12, 31), categoryId: pay.Id);
        page = await browser.ReadPageAsync("/prospera/week/safe");
        Assert.Contains("Safe to spend until Thursday 31 December", page);
        Assert.Contains("No bills are known for the next five weeks, so this may be too high.", page);

        // Closing one of its accounts takes nothing away from that.
        await scene.Api.CloseAccountAsync(new() { Id = scene.Card.Id, ClosedOn = Day(2026, 12, 24), Version = scene.Card.Version }, Ct);
        Assert.Contains("Safe to spend until Thursday 31 December", await browser.ReadPageAsync("/prospera/week/safe"));
        Assert.Contains("safe to spend until Thu 31 Dec", Words(await browser.ReadPageAsync("/prospera/week")));
    }

    [Fact]
    public async Task The_envelope_picker_says_where_the_rest_is()
    {
        var (envelope, category) = await scene.EnvelopeAsync(10000, name: "Food shop");
        // The invented name may start with a letter, and each line starts with a capital.
        category = await scene.Api.UpdateCategoryAsync(new() { Id = category.Id, Name = "takeaway", Group = category.Group, Kind = category.Kind, Version = category.Version }, Ct);

        var form = FormOf(await browser.ReadPageAsync("/prospera/week/add"), "/prospera/week/add");

        Assert.Contains("<li>Takeaway is in Food shop.</li>", form);
        Assert.DoesNotContain($"value=\"{category.Id}\"", form);

        // Once that one has stopped, another can take over.
        await scene.Api.ArchiveEnvelopeAsync(new() { Id = envelope.Id, FromWeek = Day(2026, 12, 21), Version = envelope.Version }, Ct);
        form = FormOf(await browser.ReadPageAsync("/prospera/week/add"), "/prospera/week/add");
        Assert.Contains("<li>Takeaway was in Food shop until 21 Dec 2026.</li>", form);
        Assert.Contains($"value=\"{category.Id}\"", form);
    }

    [Fact]
    public async Task Short_and_late_are_marked_with_words()
    {
        var pay = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        var (_, category) = await scene.EnvelopeAsync(10000, name: "Groceries");
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 11, 1), 20000);
        await scene.ItemAsync("wages", RecurringKind.Income, scene.Everyday, 10000, Day(2026, 12, 31), categoryId: pay.Id);
        await scene.ItemAsync("Power", RecurringKind.Bill, scene.Everyday, -50000, Day(2026, 12, 21), categoryId: category.Id);

        var page = await browser.ReadPageAsync("/prospera/week");

        Assert.Matches("""<h1 class="lead-figure lead-figure--short"><span class="visually-hidden">This week. </span>Short by \$""", page);
        Assert.Matches("""<span class="badge badge--warn"><svg [^>]*><use href="#p-alert"[^>]*>(</use>)?</svg>Late, 4 days</span>""", page);
        Assert.Contains("Planned over what comes in", page);
        Assert.Contains("Power Bill, from Groceries −$500.00", Words(page));
        Assert.Matches("a week more than comes in", await browser.ReadPageAsync("/prospera/week/plan"));
        page = await browser.ReadPageAsync("/prospera/week/safe");
        Assert.Contains("the accounts run out by", page);
        Assert.Contains("but the accounts can cover none of it.", Words(page));
        // The one after the pay comes out of what is kept for the envelope.
        Assert.Contains("Power (late) −$500.00", Words(page));
        Assert.Contains("Power, from Groceries −$500.00", Words(page));
        var home = await browser.ReadPageAsync("/prospera/overview");
        Assert.Contains("lead-figure lead-figure--short", home);
        Assert.Matches(@"\$[\d,.]+ short in the joint budget by \w{3} \d", Words(home));
    }

    [Fact]
    public async Task Budgets_views_and_periods_are_links()
    {
        await scene.WorkedExampleAsync();
        var alex = scene.Home.Alex.Id;

        var page = await browser.ReadPageAsync("/prospera/week?view=month");
        foreach (var link in (string[])["/prospera/week", "/prospera/week?view=month", $"/prospera/week?budget={alex}&view=month", "/prospera/week?view=month&date=2026-11-25", "/prospera/week?view=month&date=2027-01-25"])
        {
            Assert.Contains($"href=\"{link}\"", page);
        }

        var past = await browser.ReadPageAsync("/prospera/week?date=2026-12-16");
        Assert.Contains("Week of 14 December 2026. ", past);
        Assert.Contains("Week before", past);
        Assert.DoesNotContain("bar-today", past);
        // Nothing is earlier than the budget's first week.
        Assert.DoesNotContain("Week before", await browser.ReadPageAsync("/prospera/week?date=2026-11-03"));
        Assert.Matches($"aria-current=\"[a-z]+\"[^>]*>(<[^>]*>)*\\s*{scene.Home.Alex.DisplayName}", await browser.ReadPageAsync($"/prospera/week?budget={alex}"));
        Assert.Contains("This week. ", await browser.ReadPageAsync("/prospera/week?date=nonsense"));
        using var unknown = await browser.GetAsync($"/prospera/week?budget={Guid.NewGuid()}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Over_is_marked_with_a_word_not_only_colour()
    {
        var (envelope, category) = await scene.EnvelopeAsync(1000, name: "Fuel");
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 22), -10050, categoryId: category.Id);

        foreach (var url in new[] { "/prospera/week", $"/prospera/week/envelopes/{envelope.Id}" })
        {
            Assert.Matches("""<(span class="badge badge--debt"|p class="big big--short")><svg [^>]*><use href="#p-alert"[^>]*>(</use>)?</svg> ?Over by \$20\.50</""", await browser.ReadPageAsync(url));
        }
    }

    [Fact]
    public async Task Every_figure_links_to_its_transactions()
    {
        var (envelope, category) = await scene.EnvelopeAsync(28000, name: "Groceries");
        var income = await scene.Home.AddCategoryAsync(CategoryKind.Income);
        var loose = await scene.Home.AddCategoryAsync();
        await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 22), -8450, "In the envelope", category.Id);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 22), -1100, "In none", loose.Id);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 23), 90000, "Rent received", income.Id);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 23), -700, "Not sorted");
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 23), -800, "Not in this budget");
        await scene.TransferAsync(scene.AlexEveryday, scene.Everyday, Day(2026, 12, 21), 230000);

        var page = await browser.ReadPageAsync("/prospera/week");
        var plan = await browser.ReadPageAsync("/prospera/week/plan");
        (string Kind, string Amount, string Description)[] figures =
        [
            ("income", "$900.00", "Rent received"), ("contributions-in", "$2,300.00", "Transfer in"), ("envelopes", "$84.50", "In the envelope"),
            ("no-envelope", "$11.00", "In none"), ("unsorted", "$7.00", "Not sorted"),
        ];
        foreach (var (kind, amount, description) in figures)
        {
            var url = $"/prospera/week/transactions?kind={kind}";
            Assert.Matches($"<a [^>]*href=\"{Regex.Escape(url)}\"[^>]*><span class=\"money\">{Regex.Escape(amount)}</span></a>", plan);
            Assert.Equal([description], Descriptions(await browser.ReadPageAsync(url)));
        }

        Assert.Contains($"href=\"/prospera/week/envelopes/{envelope.Id}\"", page);
        Assert.Equal(["In the envelope"], Descriptions(await browser.ReadPageAsync($"/prospera/week/envelopes/{envelope.Id}")));

        // Sorting starts from exactly the unsorted ones, and each transaction opens where it can be changed.
        Assert.Contains("1 transaction isn't sorted, $7.00.", Words(page));
        var sort = SortLink().Match(await browser.ReadPageAsync(UnsortedLink().Match(page).Groups[1].Value)).Groups[1].Value;
        var toSort = await browser.ReadPageAsync(sort);
        Assert.Contains("Not sorted", toSort);
        Assert.DoesNotContain("In none", toSort);
        using var sent = await browser.GetAsync(Opens().Match(await browser.ReadPageAsync("/prospera/week/transactions?kind=unsorted")).Groups[1].Value, TestContext.Current.CancellationToken);
        Assert.Contains("name=\"category_id\"", sent.Headers.Location is { } panel ? await browser.ReadPageAsync(panel.OriginalString) : await sent.ReadHtmlAsync());
    }

    [Fact]
    public async Task Empty_budget_leads_to_adding_an_envelope()
    {
        var page = await browser.ReadPageAsync("/prospera/week");
        Assert.Contains("An envelope is a weekly amount for one kind of spending", page);
        var category = await scene.Home.AddCategoryAsync();

        using var added = await browser.SendFormAsync("/prospera/week/add", "/prospera/week/add", ("name", "Groceries"), ("kind", "Spending"), ("weekly_cents", "280"), ("opening_cents", ""),
            ("start_week", "2026-12-24"), ("category_ids", category.Id));

        Assert.Equal("/prospera/week", added.Headers.Location!.OriginalString);
        var envelope = Assert.Single(await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct));
        Assert.Equal(("Groceries", 28000, Day(2026, 12, 21)), (envelope.Name, envelope.WeeklyCents, envelope.StartWeek));
        Assert.Equal([category.Id], envelope.CategoryIds);
        Assert.Contains("Groceries $280.00 left Spent $0.00 of $280.00", Words(await browser.ReadPageAsync("/prospera/week")));
        // A category that is in an envelope isn't offered for the next one.
        Assert.DoesNotContain($"value=\"{category.Id}\"", await browser.ReadPageAsync("/prospera/week/add"));
    }

    [Fact]
    public async Task A_whole_budget_starts_from_what_was_spent()
    {
        var (food, meals, fuel, water) = (await scene.Home.AddCategoryAsync(), await scene.Home.AddCategoryAsync(), await scene.Home.AddCategoryAsync(), await scene.Home.AddCategoryAsync());
        for (var week = 1; week <= 6; week++)
        {
            var day = BudgetScene.Today.AddDays(-7 * week);
            foreach (var (category, cents) in new[] { (food, -20000), (meals, -6000), (fuel, -5000) }) await scene.Home.SpendAsync(scene.Card, Day(day.Year, day.Month, day.Day), cents, categoryId: category.Id);
        }

        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 1), -18000, categoryId: water.Id);
        var suggested = (await scene.Api.SuggestEnvelopesAsync(BudgetScene.Joint, Ct)).Suggestions;
        Assert.Equal(4, suggested.Count);
        Assert.Matches("<a [^>]*href=\"/prospera/week/setup\"[^>]*>Start from what you spend", await browser.ReadPageAsync("/prospera/week"));
        var page = await browser.ReadPageAsync("/prospera/week/setup");
        foreach (var offer in suggested)
        {
            Assert.Contains($"value=\"{offer.CategoryId}\" checked", page);
            Assert.Contains($"name=\"weekly_cents_{offer.CategoryId}\"", page);
        }

        // Everything wrong is said at once, beside its row, and what was typed and ticked stays.
        using var wrong = await browser.SendFormAsync("/prospera/week/setup", "/prospera/week/setup", [("take", food.Id), .. Row(food, "", "lots", "Spending"), .. Row(fuel, "Fuel", "50", "Spending")]);
        var html = await wrong.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Contains($"id=\"week-setup-name_{food.Id}-err\"", html);
        Assert.Contains($"id=\"week-setup-weekly_cents_{food.Id}-err\"", html);
        Assert.Contains($"value=\"{food.Id}\" checked", html);
        Assert.DoesNotContain($"value=\"{fuel.Id}\" checked", html);
        using var none = await browser.SendFormAsync("/prospera/week/setup", "/prospera/week/setup");
        Assert.Contains("Tick at least one envelope to add.", await none.ReadHtmlAsync());
        using var mixed = await browser.SendFormAsync("/prospera/week/setup", "/prospera/week/setup", [("take", food.Id), ("take", meals.Id), .. Row(food, "Food", "200", "Spending"), .. Row(meals, "food", "60", "SetAside")]);
        Assert.Contains($"id=\"week-setup-kind_{meals.Id}-err\"", await mixed.ReadHtmlAsync());
        Assert.Empty(await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct));

        // Two with one name are one envelope.
        using var added = await browser.SendFormAsync("/prospera/week/setup", "/prospera/week/setup", [("take", food.Id), ("take", meals.Id), ("take", water.Id),
            .. Row(food, "Food", "200", "Spending"), .. Row(meals, "food", "60", "Spending"), .. Row(water, "Water", "30", "SetAside"), .. Row(fuel, "Fuel", "50", "Spending")]);

        Assert.Equal("/prospera/week", added.Headers.Location!.OriginalString);
        var envelopes = await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct);
        Assert.Equal([("Food", 26000L, EnvelopeKind.Spending), ("Water", 3000L, EnvelopeKind.SetAside)], envelopes.Select(e => (e.Name, e.WeeklyCents, e.Kind)));
        Assert.Equal(new[] { food.Id, meals.Id }.Order(), envelopes[0].CategoryIds.Order());

        // What was left out is offered again only when asked for.
        Assert.DoesNotContain("/prospera/week/setup", await browser.ReadPageAsync("/prospera/week"));
        Assert.Contains("href=\"/prospera/week/setup\"", await browser.ReadPageAsync("/prospera/week/add"));
        page = await browser.ReadPageAsync("/prospera/week/setup");
        Assert.Contains($"name=\"weekly_cents_{fuel.Id}\"", page);
        Assert.DoesNotContain($"name=\"weekly_cents_{food.Id}\"", page);

        static (string, string)[] Row(Category category, string name, string weekly, string kind) =>
            [($"name_{category.Id}", name), ($"weekly_cents_{category.Id}", weekly), ($"kind_{category.Id}", kind)];
    }

    [Fact]
    public async Task Transfers_to_a_loan_can_be_an_envelope_too()
    {
        var request = scene.Home.NewJointAccount(AccountKind.Mortgage, -50000000);
        request.Source = BalanceSource.Transactions;
        var loan = await scene.Home.AddAsync(request);
        await scene.TransferAsync(scene.Everyday, loan, Day(2026, 12, 1), 323600);

        using var added = await browser.SendFormAsync("/prospera/week/setup", "/prospera/week/setup", ("take", loan.Id), ($"name_{loan.Id}", "Home loan"), ($"weekly_cents_{loan.Id}", "750"), ($"kind_{loan.Id}", "SetAside"));

        Assert.Equal("/prospera/week", added.Headers.Location!.OriginalString);
        var envelope = Assert.Single(await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct));
        Assert.Equal([loan.Id], envelope.AccountIds);
        Assert.Empty(envelope.CategoryIds);
    }

    [Fact]
    public async Task A_budget_without_accounts_says_what_it_needs()
    {
        var page = await browser.ReadPageAsync($"/prospera/week?budget={scene.Home.Sam.Id}");

        Assert.Contains($"only {scene.Home.Sam.DisplayName} owns", page);
        Assert.Contains("href=\"/prospera/accounts\"", page);
        Assert.DoesNotContain("/prospera/week/add", page);
    }

    [Fact]
    public async Task A_refused_envelope_keeps_what_was_typed_and_says_what_is_wrong()
    {
        var (_, category) = await scene.EnvelopeAsync(1000);
        var free = await scene.Home.AddCategoryAsync();

        using var unread = await browser.SendFormAsync("/prospera/week/add", "/prospera/week/add", ("name", ""), ("kind", "SetAside"), ("weekly_cents", "lots"), ("start_week", ""), ("category_ids", free.Id));
        var html = await unread.ReadHtmlAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unread.StatusCode);
        foreach (var field in (string[])["name", "weekly_cents", "start_week"]) Assert.Contains($"id=\"week-add-{field}-err\"", html);
        Assert.Contains("value=\"lots\"", html);
        Assert.Matches($"value=\"{free.Id}\" checked", html);
        Assert.Matches("""<option value="SetAside" selected""", html);

        using var taken = await browser.SendFormAsync("/prospera/week/add", "/prospera/week/add", ("name", "Twice"), ("kind", "Spending"), ("weekly_cents", "5"), ("start_week", "2026-12-24"), ("category_ids", category.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, taken.StatusCode);
        Assert.Contains("id=\"week-add-category_ids-err\"", await taken.ReadHtmlAsync());
    }

    [Fact]
    public async Task Money_moved_by_a_form_sent_twice_moves_once()
    {
        var (groceries, _) = await scene.EnvelopeAsync(28000, name: "Groceries");
        var (fuel, _) = await scene.EnvelopeAsync(1000, name: "Fuel");
        var action = $"/prospera/week/envelopes/{fuel.Id}/move";
        var form = await browser.ReadPageAsync(action);
        for (var i = 0; i < 2; i++)
        {
            using var moved = await browser.SendAsync(Pages.FormRequest(form, action, ("from_envelope_id", groceries.Id), ("to_envelope_id", fuel.Id), ("amount_cents", "20.50"), ("date", "2026-12-25")), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode);
        }

        Assert.Contains("Groceries, $2,219.50 left", await browser.ReadPageAsync("/prospera/week/move"));
    }

    [Fact]
    public async Task Money_moves_to_cover_an_envelope_that_is_over()
    {
        var (groceries, _) = await scene.EnvelopeAsync(28000, name: "Groceries");
        var (fuel, category) = await scene.EnvelopeAsync(1000, name: "Fuel");
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 22), -10050, categoryId: category.Id);
        var action = $"/prospera/week/envelopes/{fuel.Id}/move";
        var form = FormOf(await browser.ReadPageAsync(action), action);
        Assert.Contains("value=\"20.50\"", form);
        Assert.Matches($"""name="to_envelope_id".*value="{fuel.Id}" selected""", form.ReplaceLineEndings(" "));

        using var unchosen = await browser.SendFormAsync(action, action, ("from_envelope_id", ""), ("to_envelope_id", fuel.Id), ("amount_cents", "20.50"), ("date", "2026-12-25"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unchosen.StatusCode);
        Assert.Contains($"id=\"week-envelopes-{fuel.Id}-move-from_envelope_id-err\"", await unchosen.ReadHtmlAsync());
        using var same = await browser.SendFormAsync(action, action, ("from_envelope_id", fuel.Id), ("to_envelope_id", fuel.Id), ("amount_cents", "20.50"), ("date", "2026-12-25"));
        Assert.Contains($"id=\"week-envelopes-{fuel.Id}-move-to_envelope_id-err\"", await same.ReadHtmlAsync());

        using var moved = await browser.SendFormAsync(action + "?view=month", action, ("from_envelope_id", groceries.Id), ("to_envelope_id", fuel.Id), ("amount_cents", "20.50"), ("date", "2026-12-25"), ("note", "Cover"));
        Assert.Equal($"/prospera/week/envelopes/{fuel.Id}?view=month", moved.Headers.Location!.OriginalString);
        // The week's own button starts from none of them, and the old address of the form is the envelope's.
        Assert.Contains("href=\"/prospera/week/move\"", await browser.ReadPageAsync("/prospera/week"));
        Assert.Contains("Groceries, $2,219.50 left", await browser.ReadPageAsync("/prospera/week/move"));
        using var before = await browser.GetAsync($"/prospera/week/move/{fuel.Id}", Ct);
        Assert.Equal(action, before.Headers.Location!.OriginalString);
        Assert.DoesNotContain("Over by", await browser.ReadPageAsync("/prospera/week"));

        // Some goes on the envelope's own page, to money without a job. Then the first is taken back there.
        var page = $"/prospera/week/envelopes/{fuel.Id}";
        using var out_ = await browser.SendFormAsync($"{page}/move", $"{page}/move", ("from_envelope_id", groceries.Id), ("to_envelope_id", "none"), ("amount_cents", "1"), ("date", "2026-12-25"));
        Assert.Equal(page, out_.Headers.Location!.OriginalString);
        var moves = await scene.Api.ListMovesAsync(new() { BudgetId = BudgetScene.Joint }, Ct);
        Assert.Equal(["", fuel.Id], moves.Select(m => m.ToEnvelopeId));
        Assert.Contains("In from Groceries", await browser.ReadPageAsync(page));
        using var back = await browser.SendFormAsync(page, $"{page}/moves/{moves[1].Id}/delete");
        Assert.Equal(page, back.Headers.Location!.OriginalString);
        Assert.Contains("Over by $20.50", await browser.ReadPageAsync(page));
    }

    [Fact]
    public async Task An_envelopes_amount_changes_from_a_week_on()
    {
        var (envelope, _) = await scene.EnvelopeAsync(9000, name: "Eating out");
        var page = $"/prospera/week/envelopes/{envelope.Id}";

        using var wrong = await browser.SendFormAsync($"{page}/amount", $"{page}/amount", ("weekly_cents", "-5"), ("from_week", "2026-10-01"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Contains($"id=\"week-envelopes-{envelope.Id}-amount-weekly_cents-err\"", await wrong.ReadHtmlAsync());
        using var early = await browser.SendFormAsync($"{page}/amount", $"{page}/amount", ("weekly_cents", "95"), ("from_week", "2026-10-01"));
        Assert.Contains($"id=\"week-envelopes-{envelope.Id}-amount-from_week-err\"", await early.ReadHtmlAsync());

        using var saved = await browser.SendFormAsync($"{page}/amount", $"{page}/amount", ("weekly_cents", "95"), ("from_week", "2026-12-16"));
        Assert.Equal(page, saved.Headers.Location!.OriginalString);
        var html = await browser.ReadPageAsync(page);
        Assert.Contains("From 14 Dec 2026", html);
        Assert.Contains("From 2 Nov 2026", html);
        Assert.Equal(9500, (await scene.WeekAsync()).Envelopes.Single().BudgetCents);
        Assert.Equal(9000, (await scene.WeekAsync(date: Day(2026, 12, 9))).Envelopes.Single().BudgetCents);
    }

    [Fact]
    public async Task An_envelope_is_edited_stopped_and_brought_back_and_an_old_page_is_refused()
    {
        var (envelope, category) = await scene.EnvelopeAsync(9000, name: "Eating out");
        var other = await scene.Home.AddCategoryAsync();
        var page = $"/prospera/week/envelopes/{envelope.Id}";
        var old = await browser.ReadPageAsync(page + "/edit");
        var oldStop = await browser.ReadPageAsync(page + "/stop");
        Assert.Matches($"value=\"{category.Id}\" checked", old);
        (string, string)[] fields = [("name", "Meals out"), ("kind", "Spending"), ("position", "3"), ("category_ids", category.Id), ("category_ids", other.Id)];

        using var saved = await browser.SendAsync(Pages.FormRequest(old, $"{page}/edit", fields), Ct);
        Assert.Equal(page, saved.Headers.Location!.OriginalString);
        Assert.Matches("<h1[^>]*>Meals out</h1>", await browser.ReadPageAsync(page));
        Assert.Equal(new[] { category.Id, other.Id }.Order(), Assert.Single(await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct)).CategoryIds.Order());

        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), $"{page}/edit", fields), Ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("This changed since you opened it", await stale.ReadHtmlAsync());
        using var staleStop = await browser.SendAsync(Pages.FormRequest(oldStop, $"{page}/stop", ("from_week", "2026-12-21")), Ct);
        Assert.Equal(HttpStatusCode.Conflict, staleStop.StatusCode);

        using var stopped = await browser.SendFormAsync($"{page}/stop", $"{page}/stop", ("from_week", "2026-12-21"));
        Assert.Equal(page, stopped.Headers.Location!.OriginalString);
        Assert.Contains("It stopped on 21 Dec 2026", Words(await browser.ReadPageAsync(page)));
        Assert.DoesNotContain("Meals out</a>", await browser.ReadPageAsync("/prospera/week"));
        Assert.Contains("Meals out</a>", await browser.ReadPageAsync("/prospera/week/settings"));

        using var back = await browser.SendFormAsync(page, $"{page}/restore");
        Assert.Equal(page, back.Headers.Location!.OriginalString);
        Assert.Contains("Meals out</a>", await browser.ReadPageAsync("/prospera/week"));
    }

    [Fact]
    public async Task Settings_change_the_start_and_which_accounts_count()
    {
        const string Page = "/prospera/week/settings";
        var start = $"{Page}/{BudgetScene.Joint}/start";
        var old = await browser.ReadPageAsync(start);

        using var empty = await browser.SendFormAsync(start, start, ("start_week", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        Assert.Contains($"id=\"week-settings-{BudgetScene.Joint}-start-start_week-err\"", await empty.ReadHtmlAsync());
        using var saved = await browser.SendFormAsync(start, start, ("start_week", "2026-10-07"));
        Assert.Equal(Page, saved.Headers.Location!.OriginalString);
        Assert.Contains("Joint 5 Oct 2026", Words(await browser.ReadPageAsync(Page)));
        using var stale = await browser.SendAsync(Pages.FormRequest(Pages.InAnotherTab(old), start, ("start_week", "2026-10-14")), Ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var card = $"{Page}/accounts/{scene.Card.Id}";
        using var out_ = await browser.SendFormAsync(card, card + "/leave");
        Assert.Equal(Page, out_.Headers.Location!.OriginalString);
        Assert.DoesNotContain(scene.Card.Id, (await scene.Api.ListBudgetsAsync(Ct))[0].AccountIds);
        Assert.Contains("Not counted", await browser.ReadPageAsync(Page));
        using var in_ = await browser.SendFormAsync(card, card + "/count");
        Assert.Contains(scene.Card.Id, (await scene.Api.ListBudgetsAsync(Ct))[0].AccountIds);
    }

    [Fact]
    public async Task Budget_changes_read_as_sentences()
    {
        var (envelope, _) = await scene.EnvelopeAsync(9000, name: "Eating out");
        await scene.Api.SetEnvelopeAmountAsync(new() { Id = envelope.Id, WeeklyCents = 9500, FromWeek = Day(2026, 12, 21) }, Ct);
        envelope = await scene.Api.ArchiveEnvelopeAsync(new() { Id = envelope.Id, FromWeek = Day(2027, 1, 4), Version = envelope.Version }, Ct);
        await scene.Api.RestoreEnvelopeAsync(new() { Id = envelope.Id, Version = envelope.Version }, Ct);
        var move = await scene.Api.MoveMoneyAsync(new() { BudgetId = BudgetScene.Joint, ToEnvelopeId = envelope.Id, AmountCents = 500 }, Ct);
        await scene.Api.SetBudgetAccountAsync(new() { AccountId = scene.Card.Id, InBudget = false }, Ct);

        var html = await browser.ReadPageAsync($"/prospera/changes?record_id={envelope.Id}");
        foreach (var words in (string[])
            ["added the envelope Eating out to the joint budget", "changed the envelope Eating out from $90.00 to $95.00 a week, from 21 Dec 2026",
             "stopped the envelope Eating out from 4 Jan 2027", "brought back the envelope Eating out"]) Assert.Contains(words, html);
        foreach (var code in (string[])["_cents", "start_week", "archived_from", "SetAside"]) Assert.DoesNotContain(code, html);
        Assert.Contains("moved $5.00 from money not given a job to Eating out, in the joint budget", await browser.ReadPageAsync($"/prospera/changes?record_id={move.Id}"));
        Assert.Contains("changed when the joint budget starts from 21 Dec 2026 to 2 Nov 2026", await browser.ReadPageAsync($"/prospera/changes?record_id={BudgetScene.Joint}"));
        Assert.Contains("took Test account out of the budgets", await browser.ReadPageAsync($"/prospera/changes?record_id={scene.Card.Id}"));
    }

    /// <summary>What each envelope has left, and the totals, are what the API says: on the page, on the envelope's own and on the plan.</summary>
    private async Task AssertFiguresAsync(string page, string planUrl, BudgetPeriod period)
    {
        Assert.NotEmpty(period.Envelopes);
        foreach (var line in period.Envelopes)
        {
            Assert.Contains($"{line.Name} {Server.Web.MoneyText.Format(line.LeftCents)} left", Words(page));
            var own = await OwnAsync(page, line.Name);
            Assert.Contains($"budget {Server.Web.MoneyText.Format(line.BudgetCents)}{(line.CarriedInCents == 0 ? "" : $" Carried in {Server.Web.MoneyText.Format(line.CarriedInCents)}")}", own);
            Assert.Contains($"Spent {Server.Web.MoneyText.Format(-line.SpentCents)} Left {Server.Web.MoneyText.Format(line.LeftCents)}", own);
        }

        var plan = Words(await browser.ReadPageAsync(planUrl));
        Assert.Contains($"Left in all envelopes {Server.Web.MoneyText.Format(period.Envelopes.Sum(e => e.LeftCents))}", plan);
        Assert.Contains($"Envelopes {Server.Web.MoneyText.Format(period.Envelopes.Sum(e => e.BudgetCents))} {Server.Web.MoneyText.Format(period.Envelopes.Sum(e => e.SpentCents))}", plan);
    }

    /// <summary>The words of the panel that an envelope's row on the page opens.</summary>
    private async Task<string> OwnAsync(string page, string envelope) =>
        Words(await browser.ReadPageAsync(WebUtility.HtmlDecode(EnvelopeLinks().Matches(page).Single(m => m.Groups[2].Value == envelope).Groups[1].Value)));

    /// <summary>The page as it reads, without its tags.</summary>
    private static string Words(string html) => Spaces().Replace(Spaces().Replace(Tags().Replace(html, " "), " "), " ").Replace("( ", "(").Replace(" )", ")").Replace(" ,", ",");

    private static IEnumerable<string> Descriptions(string html) => Described().Matches(html).Select(m => m.Groups[1].Value);

    private static string FormOf(string html, string action) => Regex.Match(html, $"""<form [^>]*action="{Regex.Escape(action)}".*?</form>""", RegexOptions.Singleline).Value;

    [GeneratedRegex("""href="(/prospera/week/envelopes/[^"]*)"[^>]*>([^<]+)</a>""")]
    private static partial Regex EnvelopeLinks();

    [GeneratedRegex("""href="(/prospera/week/transactions\?kind=unsorted[^"]*)""")]
    private static partial Regex UnsortedLink();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex("""<a class="row-name[^>]*>([^<]*)<""")]
    private static partial Regex Described();

    [GeneratedRegex("""<a class="row-name[^"]*" href="([^"#]*)""")]
    private static partial Regex Opens();

    [GeneratedRegex("""<a class="btn" href="([^"]*)">Sort them""")]
    private static partial Regex SortLink();

    [Fact]
    public async Task Safe_to_spend_warns_of_old_balances_and_missed_bills()
    {
        var category = await scene.Home.AddCategoryAsync();
        foreach (var day in new[] { 1, 4, 7 }) await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, day), 200000);
        await scene.Home.SpendAsync(scene.Card, Day(2026, 12, 18), -100);
        await scene.ItemAsync("Rent", RecurringKind.Bill, scene.Everyday, -200000, Day(2026, 12, 10), categoryId: category.Id);

        var page = Words(await browser.ReadPageAsync("/prospera/week/safe"));
        Assert.Contains("Latest transaction 7 Dec 2026", page);
        Assert.Contains("Latest transaction 18 Dec 2026", page);
        Assert.Contains($"This may be wrong. The latest transaction in {scene.Everyday.Name} is 18 days old.", page);
        Assert.Contains("No payment was found for Rent (10 Dec). If it was paid, this is too high.", page);
        var html = await browser.ReadPageAsync("/prospera/week/safe");
        Assert.Matches("href=\"/prospera/import\"[^>]*>Import", html);
        Assert.Contains("href=\"/prospera/recurring#due\"", html);
        Assert.Contains("May be wrong: old balances and a missed bill.", Words(await browser.ReadPageAsync("/prospera/overview")));

        // Seven days old is fine, and so is the bill once it is found.
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 11), -200000, "Rent");
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 18), -100);
        page = Words(await browser.ReadPageAsync("/prospera/week/safe"));
        Assert.DoesNotContain("This may be wrong", page);
        Assert.DoesNotContain("No payment was found", page);
        Assert.DoesNotContain("May be wrong", Words(await browser.ReadPageAsync("/prospera/overview")));
    }

    [Fact]
    public async Task Safe_to_spend_says_when_a_closed_account_had_bills()
    {
        var closing = await scene.Home.AddAsync(scene.Home.NewJointAccount());
        await scene.ItemAsync("Rent", RecurringKind.Bill, closing, -200000, Day(2026, 12, 28), categoryId: (await scene.Home.AddCategoryAsync()).Id);
        await scene.Home.CloseAsync(closing);

        var page = Words(await browser.ReadPageAsync("/prospera/week/safe"));
        Assert.Contains("Rent isn't counted, because its account is closed", page);
        // Only the two that are open are listed. All have one name.
        Assert.Equal(2, Regex.Count(page, $"In {closing.Name}"));
        Assert.Contains("Leaves out 1 item on a closed account", Words(await browser.ReadPageAsync("/prospera/overview")));
    }

    [Fact]
    public async Task A_budget_that_starts_later_can_start_from_what_was_spent()
    {
        var food = await scene.Home.AddCategoryAsync();
        for (var week = 1; week <= 6; week++)
        {
            var day = BudgetScene.Today.AddDays(-7 * week);
            await scene.Home.SpendAsync(scene.Card, Day(day.Year, day.Month, day.Day), -20000, categoryId: food.Id);
        }

        var joint = (await scene.Api.ListBudgetsAsync(Ct)).Single(b => b.Id == BudgetScene.Joint);
        await scene.Api.UpdateBudgetAsync(new() { Id = joint.Id, StartWeek = Day(2027, 1, 4), Version = joint.Version }, Ct);

        using var added = await browser.SendFormAsync("/prospera/week/setup", "/prospera/week/setup", ("take", food.Id), ($"name_{food.Id}", "Food"), ($"weekly_cents_{food.Id}", "200"), ($"kind_{food.Id}", "Spending"));

        Assert.Equal("/prospera/week", added.Headers.Location!.OriginalString);
        Assert.Equal(("Food", Day(2027, 1, 4)), Assert.Single(await scene.Api.ListEnvelopesAsync(BudgetScene.Joint, ct: Ct)) is var made ? (made.Name, made.StartWeek) : default);
        // One that was asked for is still refused.
        await Assert.ThrowsAsync<Foyer.ApiValidationException>(() => scene.EnvelopeAsync(100));
    }

    [Fact]
    public async Task Money_that_is_not_here_yet_is_listed_apart()
    {
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 20), 100000);
        await scene.ItemAsync("Salary", RecurringKind.Income, scene.Everyday, 250000, Day(2026, 12, 24), categoryId: (await scene.Home.AddCategoryAsync(CategoryKind.Income)).Id);
        await scene.ItemAsync("Contribution", RecurringKind.Transfer, scene.AlexEveryday, -230000, Day(2026, 12, 24), Frequency.Fortnightly, scene.Everyday);
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 24), -230000, "Contribution");

        var page = Words(await browser.ReadPageAsync("/prospera/week/safe"));

        // First, before the figure it lowers.
        Assert.Contains($"Money coming in isn't here yet, so it isn't counted: Contribution : $2,300.00 from {scene.Home.Alex.DisplayName}, sent but not in Test account yet Salary : $2,500.00 due on 24 December Import the latest files", page);
        Assert.Contains("$4,800.00 coming in isn't here yet, so it isn't counted.", Words(await browser.ReadPageAsync("/prospera/overview")));
        Assert.Contains("Not here yet Contribution Sent, not in this account yet +$2,300.00 Salary Was due 24 Dec +$2,500.00", page);
        Assert.Contains("Not here yet, 1 day late", Words(await browser.ReadPageAsync("/prospera/week")));
        Assert.Contains("In Test account Latest transaction 20 Dec 2026 $1,000.00", page);
        Assert.DoesNotContain("Not here yet", Words(await browser.ReadPageAsync($"/prospera/week/safe?budget={scene.Home.Alex.Id}")));
    }

    [Fact]
    public async Task Money_out_that_only_the_other_account_shows_says_so()
    {
        await scene.ItemAsync("Contribution", RecurringKind.Transfer, scene.AlexEveryday, -230000, Day(2026, 12, 24), Frequency.Fortnightly, scene.Everyday);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 24), 230000, "Contribution");

        Assert.Contains("Arrived in Test account; not seen leaving Test account yet", Words(await browser.ReadPageAsync($"/prospera/week?budget={scene.Home.Alex.Id}")));
    }

    /// <summary>What the household sees each payday until it imports: the figure has dropped, and the reason comes first.</summary>
    [Fact]
    public async Task A_contribution_that_has_not_come_is_the_first_thing_said()
    {
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 20), 500000);
        var item = await scene.ItemAsync("Contribution", RecurringKind.Transfer, scene.AlexEveryday, -230000, Day(2026, 12, 24), Frequency.Fortnightly, scene.Everyday);

        // The page itself has it in a few words, beside the figure.
        Assert.Contains("$2,300.00 isn't here yet", Words(await browser.ReadPageAsync("/prospera/week")));
        var html = await browser.ReadPageAsync("/prospera/week/safe");

        var page = Words(html);
        var said = page.IndexOf($"$2,300.00 due from {scene.Home.Alex.DisplayName} on 24 December isn't here yet, so it isn't counted. Import the latest files to bring this up to date.", StringComparison.Ordinal);
        Assert.InRange(said, 0, page.IndexOf("Safe to spend until", StringComparison.Ordinal));
        var panel = html[html.IndexOf("How safe to spend is worked out", StringComparison.Ordinal)..html.IndexOf("Safe to spend until", StringComparison.Ordinal)];
        Assert.Contains("href=\"/prospera/import\"", panel);
        Assert.Contains($"/prospera/recurring/{item.Id}", panel);
        Assert.Contains("$2,300.00 coming in isn't here yet, so it isn't counted.", Words(await browser.ReadPageAsync("/prospera/overview")));
    }

    [Fact]
    public async Task A_missed_transfer_that_arrived_is_not_called_unpaid()
    {
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 1), 500000);
        await scene.ItemAsync("Contribution", RecurringKind.Transfer, scene.AlexEveryday, -230000, Day(2026, 12, 3), other: scene.Everyday);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 3), 230000, "Contribution");

        var page = Words(await browser.ReadPageAsync($"/prospera/week/safe?budget={scene.Home.Alex.Id}"));

        Assert.Contains("Contribution (3 Dec) arrived, but was never seen leaving Test account. If it left, this is too high.", page);
        Assert.DoesNotContain("No payment was found", page);
    }

    [Fact]
    public async Task Pay_due_today_is_listed_on_the_day_it_counts_from()
    {
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 20), 100000);
        await scene.ItemAsync("Salary", RecurringKind.Income, scene.Everyday, 250000, Day(2026, 12, 25), categoryId: (await scene.Home.AddCategoryAsync(CategoryKind.Income)).Id);

        var page = Words(await browser.ReadPageAsync("/prospera/week/safe"));

        Assert.Contains("Fri 25 Dec Nothing $1,000.00", page);
        Assert.Contains("Sat 26 Dec Salary +$2,500.00 $3,500.00", page);
    }

    [Fact]
    public async Task On_payday_the_figure_is_for_today_until_the_pay_is_here()
    {
        var pay = (await scene.Home.AddCategoryAsync(CategoryKind.Income)).Id;
        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 20), 100000);
        await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, 20), 100000);
        await scene.ItemAsync("Salary", RecurringKind.Income, scene.AlexEveryday, 250000, Day(2026, 12, 25), Frequency.Fortnightly, categoryId: pay);
        await scene.ItemAsync("Contribution", RecurringKind.Transfer, scene.AlexEveryday, -50000, Day(2026, 12, 25), Frequency.Fortnightly, scene.Everyday);
        var alex = $"/prospera/week/safe?budget={scene.Home.Alex.Id}";

        // The browser is Kim's, so only Kim's own is "your pay".
        Assert.Contains("Safe to spend today $500.00 Salary is due today. It counts once it's here.", Words(await browser.ReadPageAsync(alex)));
        var request = scene.Home.NewAccount();
        request.Owners[0].PersonId = kim.Id;
        var kims = await scene.Home.AddAsync(request);
        await scene.Home.SpendAsync(kims, Day(2026, 12, 20), 70000);
        await scene.ItemAsync("Wages", RecurringKind.Income, kims, 250000, Day(2026, 12, 25), Frequency.Fortnightly, categoryId: pay);
        Assert.Contains("Safe to spend today $700.00 Your pay is due today. It counts once it's here.", Words(await browser.ReadPageAsync($"/prospera/week/safe?budget={kim.Id}")));
        Assert.Contains("Safe to spend today $1,000.00 Contribution is due today. It counts once it's here.", Words(await browser.ReadPageAsync("/prospera/week/safe")));
        var overview = Words(await browser.ReadPageAsync("/prospera/overview"));
        Assert.Contains("$1,000.00 safe to spend in the joint budget today", overview);
        Assert.Contains("Fri 25 + In", overview);
        Assert.DoesNotContain("until Sat 26 Dec", overview);
        // Another budget leads when it is chosen, and one that isn't there leads to the first.
        Assert.Contains($"$700.00 safe to spend in {kim.DisplayName}'s budget today", Words(await browser.ReadPageAsync($"/prospera/overview?budget={kim.Id}")));
        Assert.Contains("$1,000.00 safe to spend in the joint budget today", Words(await browser.ReadPageAsync("/prospera/overview?budget=nobody")));

        await scene.Home.SpendAsync(scene.AlexEveryday, Day(2026, 12, 25), 250000, "Salary", pay);
        Assert.Contains("Safe to spend until Friday 8 January", Words(await browser.ReadPageAsync(alex)));
    }
}
