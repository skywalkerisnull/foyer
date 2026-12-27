using System.Net;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Case = Prospera.Contracts.V1.ScenarioChange.ChangeOneofCase;

namespace Prospera.IntegrationTests;

/// <summary>The What if pages. Each test has a database of its own, because a forecast is of everything in it.</summary>
[Collection(ProsperaCollection.Name)]
public sealed partial class WhatIfPageTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private readonly ProsperaFactory host = fixture.OnNewDatabase(new DateOnly(2026, 12, 28));
    private Household home = null!;
    private HttpClient browser = null!;
    private ProsperaApiClient api = null!;
    private Account everyday = null!, loan = null!, shares = null!;
    private RecurringItem pay = null!, bill = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var subject = ProsperaFixture.NewSubject();
        home = await CreateAsync(fixture, host, subject);
        browser = await ProsperaFixture.PageClientAsync(host, subject);
        api = new(home.Client);
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        browser?.Dispose();
        await host.DisposeAsync();
    }

    /// <summary>An everyday account, a loan with terms, shares with a rate of their own, a pay, a bill and an envelope.</summary>
    private async Task FurnishAsync()
    {
        var request = home.NewJointAccount(opening: 20_000_000);
        request.Name = "Everyday";
        everyday = await home.AddAsync(request);
        request = home.NewAccount(AccountKind.Mortgage, -50_000_000);
        (request.Name, request.Source) = ("Home loan", BalanceSource.Transactions);
        loan = await home.AddAsync(request);
        await api.SetAccountTermsAsync(new()
        {
            AccountId = loan.Id,
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Day(2051, 1, 1), RepaymentFrequency = Frequency.Monthly,
                FirstRepayment = Day(2027, 1, 1), PaidFromAccountId = everyday.Id, ChargeDay = 1,
            },
        }, Ct);
        request = home.NewAccount(AccountKind.Shares);
        request.Name = "Index fund";
        shares = await home.AddAsync(request);
        await home.RecordAsync(shares, Day(2026, 12, 1), 1_000_000);
        await api.SetAccountTermsAsync(new() { AccountId = shares.Id, Growth = new() { YearlyRateBp = 700 } }, Ct);
        pay = await ItemAsync(RecurringKind.Income, 600_000, "Salary", home.Alex.Id);
        await api.SetPayDetailAsync(new() { ItemId = pay.Id, GrossYearlyCents = 9_600_000, NetPerPayCents = 600_000 }, Ct);
        bill = await ItemAsync(RecurringKind.Bill, -10_000, "Internet");
        await home.SpendAsync(everyday, Day(2026, 12, 15), -10_000);
        await home.SpendAsync(everyday, Day(2026, 12, 27), -10_000);
    }

    private async Task<RecurringItem> ItemAsync(RecurringKind kind, long cents, string name, string person = "") => await api.CreateRecurringItemAsync(new()
    {
        Name = name, Kind = kind, AccountId = everyday.Id, PersonId = person, AmountCents = cents, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 10), MatchText = name,
        CategoryId = (await home.AddCategoryAsync(kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending)).Id,
    }, Ct);

    private async Task<Scenario> ScenarioAsync(string name, params ScenarioChange[] changes)
    {
        var scenario = await api.CreateScenarioAsync(new() { Name = name }, Ct);
        foreach (var change in changes) scenario = await api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = change }, Ct);
        return scenario;
    }

    private static ScenarioChange Rates(int bp) => new() { ShiftRates = new() { Scope = RateScope.Both, From = Day(2027, 2, 1), DeltaBp = bp } };
    private ScenarioChange Buy(string name, long cents) => new() { OneOff = new() { On = Day(2027, 3, 1), FromAccountId = everyday.Id, AmountCents = cents, Name = name } };

    /// <summary>
    /// Opens a page and sends one of its forms as a browser would: every field as it was filled in, except those given. A form that
    /// opens in a panel is at its own address, with the page's query.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(string page, string action, params (string Name, string Value)[] typed)
    {
        if (page.Split('?')[0] != action && !Forms().Matches(await browser.ReadPageAsync(page)).Any(IsIt)) page = action + (page.Contains('?', StringComparison.Ordinal) ? page[page.IndexOf('?', StringComparison.Ordinal)..] : "");
        var form = Forms().Matches(await browser.ReadPageAsync(page)).Single(IsIt);
        var fields = Controls().Matches(form.Value).SelectMany(Sent).Where(f => typed.All(t => t.Name != f.Name)).Concat(typed);
        return await browser.PostAsync(form.Groups["action"].Value, new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Name, f.Value))), Ct);

        bool IsIt(Match f) => f.Groups["action"].Value.Split('?')[0] == action;

        static IEnumerable<(string Name, string Value)> Sent(Match control)
        {
            var tag = control.Groups["tag"].Value;
            if (Of(tag, "name") is not { } name) return [];
            if (tag.StartsWith("<select", StringComparison.Ordinal))
            {
                var options = Options().Matches(control.Value).Select(o => o.Value).ToList();
                return [(name, Of(options.Find(o => o.Contains(" selected", StringComparison.Ordinal)) ?? options[0], "value") ?? "")];
            }

            var ticks = Of(tag, "type") is "checkbox" or "radio";
            return ticks && !tag.Contains(" checked", StringComparison.Ordinal) ? [] : [(name, Of(tag, "value") ?? "")];
        }

        static string? Of(string tag, string attribute) => Regex.Match(tag, $" {attribute}=\"([^\"]*)\"") is { Success: true } found ? found.Groups[1].Value : null;
    }

    [GeneratedRegex("""<form [^>]*action="(?<action>[^"]*)".*?</form>""", RegexOptions.Singleline)] private static partial Regex Forms();
    [GeneratedRegex("(?<tag><input [^>]*>)|(?<tag><select [^>]*>).*?</select>", RegexOptions.Singleline)] private static partial Regex Controls();
    [GeneratedRegex("<option [^>]*>")] private static partial Regex Options();

    /// <summary>The words of a page, without its markup.</summary>
    private static string Words(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, " ")), " ");

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    [Fact]
    public async Task Without_accounts_the_page_says_where_to_begin()
    {
        var html = await browser.ReadPageAsync("/prospera/whatif");

        Assert.Contains("Nothing to look ahead from yet", html);
        Assert.DoesNotContain("/prospera/whatif/add", html);
    }

    [Theory]
    [InlineData("mortgage", Case.SetRepayment)]
    [InlineData("property", Case.BuyProperty)]
    [InlineData("job", Case.ChangePay)]
    [InlineData("leave", Case.ChangePay)]
    [InlineData("car", Case.BuyCar)]
    [InlineData("saving", Case.ChangeSpending)]
    [InlineData("rates", Case.ShiftRates)]
    public async Task Each_question_can_be_answered_as_it_is_filled_in(string start, Case expected)
    {
        await FurnishAsync();
        Assert.Contains($"/prospera/whatif/new?start={start}\"", await browser.ReadPageAsync("/prospera/whatif"));

        // Only a car's price is not something the household's accounts say.
        (string, string)[] typed = start == "car" ? [("price_cents", "40,000")] : [];
        using var sent = await SendAsync($"/prospera/whatif/new?start={start}", "/prospera/whatif/new/add", typed);

        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        var scenario = Assert.Single(await api.ListScenariosAsync(Ct));
        Assert.Equal($"/prospera/whatif/{scenario.Id}", sent.Headers.Location!.OriginalString);
        Assert.Equal(expected, Assert.Single(scenario.Changes).ChangeCase);
        Assert.DoesNotContain("in these figures:", await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}"));
    }

    [Fact]
    public async Task Paying_faster_starts_from_the_repayment_now_and_leads_with_the_answer()
    {
        await FurnishAsync();
        var form = Words(await browser.ReadPageAsync("/prospera/whatif/new?start=mortgage"));
        Assert.Matches(@"Home loan is repaid \$3,[0-9]{3}\.[0-9]{2} each time now\.", form);

        using var sent = await SendAsync("/prospera/whatif/new?start=mortgage", "/prospera/whatif/new/add");

        var words = Words(await browser.ReadPageAsync(sent.Headers.Location!.OriginalString + "?years=10"));
        Assert.Contains("By December 2036", words);
        Assert.Contains("better off", words);
        Assert.Matches(@"You'd be loan-free in \w+ 20[0-9]{2}, [0-9]+ years?( and [0-9]+ months?)? sooner than on today's plan\.", words);
        Assert.Contains("The least cash you'd have is", words);
        // The graph, then the answer in a line, then the figures, then everything in words, the budget before net worth.
        string[] order = ["Everyday, offset and savings accounts together", "To spend or save", "Against today's plan, by", "More about", "Money to spend or save, against today's plan", "better off"];
        var at = order.Select(each => words.IndexOf(each, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, at);
        Assert.Equal(at.Order(), at);
    }

    [Fact]
    public async Task A_first_change_that_is_refused_leaves_nothing_behind()
    {
        await FurnishAsync();

        using var refused = await SendAsync("/prospera/whatif/new?start=mortgage", "/prospera/whatif/new/add", ("from", ""));
        using var unknown = await SendAsync("/prospera/whatif/new?start=property", "/prospera/whatif/new/add", ("deposit_cents", "99,000,000"));
        using var unnamed = await SendAsync("/prospera/whatif/new?start=rates", "/prospera/whatif/new/add", (ScenarioForms.NameField, ""));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Enter a date.", await refused.ReadHtmlAsync());
        Assert.Contains("This is more than the price.", await unknown.ReadHtmlAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unnamed.StatusCode);
        Assert.Contains($"id=\"whatif-new-add-{ScenarioForms.NameField}-err\"", await unnamed.ReadHtmlAsync());
        Assert.Empty(await api.ListScenariosAsync(Ct));
    }

    /// <summary>A take-home pay from a payslip may have a study loan repayment in it, which nothing here can work out for less pay.</summary>
    [Fact]
    public async Task Less_of_a_pay_with_its_own_take_home_says_a_study_loan_is_not_worked_out_again()
    {
        const string InForm = "If less is worked, a study loan (HELP) repayment isn't worked out again.", InRow = "A study loan (HELP) repayment isn't worked out again";
        await FurnishAsync();
        ScenarioChange Pay(int? percent, long? gross = null)
        {
            var change = new ChangePayChange { PayId = pay.Id, From = Day(2027, 2, 1) };
            if (percent is { } bp) change.PercentBp = bp;
            if (gross is { } cents) change.GrossYearlyCents = cents;
            return new() { ChangePay = change };
        }

        var part = await ScenarioAsync("Part-time", Pay(6_000));
        Assert.Contains($"From 1 Feb 2027. {InRow}", await RowsAsync(part));
        Assert.Contains(InForm, Words(await browser.ReadPageAsync($"/prospera/whatif/{part.Id}/changes/{part.Changes[0].Id}/save")));
        foreach (var start in (string[])["job", "leave"]) Assert.Contains(InForm, Words(await browser.ReadPageAsync($"/prospera/whatif/new?start={start}")));

        // No pay has no repayment, and another salary's take-home is an estimate, not the pay's own.
        foreach (var other in (ScenarioChange[])[Pay(0), Pay(10_000), Pay(null, 7_000_000), Pay(6_000, 7_000_000)]) Assert.DoesNotContain(InRow, await RowsAsync(await ScenarioAsync("Other", other)));
        Assert.DoesNotContain(InRow, await RowsAsync(await ScenarioAsync("Both", Pay(null, 7_000_000), Pay(6_000))));

        await api.SetPayDetailAsync(new() { ItemId = pay.Id, Version = (await api.GetPayDetailAsync(pay.Id, Ct)).Version, GrossYearlyCents = 9_600_000 }, Ct);
        Assert.DoesNotContain(InRow, await RowsAsync(part));
        Assert.DoesNotContain(InForm, Words(await browser.ReadPageAsync("/prospera/whatif/new?start=job")));

        async Task<string> RowsAsync(Scenario scenario) => Words(await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}"));
    }

    [Fact]
    public async Task Each_change_form_saves_and_is_edited()
    {
        await FurnishAsync();
        await home.RecordAsync(await home.AddAsync(AccountKind.Super), Day(2026, 12, 1), 5_000_000);
        var scenario = await ScenarioAsync("Everything");
        var page = $"/prospera/whatif/{scenario.Id}";
        var typed = new Dictionary<string, (string, string)[]>
        {
            ["one-off"] = [("name", "Holiday"), ("amount_cents", "5,000")],
            ["new-pay"] = [("name", "Weekend job"), ("gross_yearly_cents", "20,000")],
            ["new-item"] = [("name", "School fees"), ("amount_cents", "400")],
            ["car"] = [("price_cents", "40,000"), ("deposit_cents", "10,000")],
        };

        foreach (var kind in ScenarioKinds.All)
        {
            using var sent = await SendAsync($"{page}/changes/add?add={kind.Slug}", $"{page}/changes/add", typed.GetValueOrDefault(kind.Slug, []));
            Assert.True(sent.StatusCode == HttpStatusCode.Redirect, $"{kind.Slug}: {Words(await sent.ReadHtmlAsync())}");
            scenario = await api.GetScenarioAsync(scenario.Id, Ct);
            Assert.Equal(kind.Case, scenario.Changes[^1].ChangeCase);
        }

        // Sending each form as it opens changes nothing: every figure was in it.
        foreach (var change in scenario.Changes)
        {
            using var sent = await SendAsync($"{page}/changes/{change.Id}/save", $"{page}/changes/{change.Id}/save");
            Assert.True(sent.StatusCode == HttpStatusCode.Redirect, $"{change.Summary}: {Words(await sent.ReadHtmlAsync())}");
        }

        Assert.Equal(scenario.Changes, (await api.GetScenarioAsync(scenario.Id, Ct)).Changes);
    }

    [Fact]
    public async Task Percentages_are_an_amount_and_a_direction_and_show_what_they_come_to()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Dearer");
        var page = $"/prospera/whatif/{scenario.Id}";

        using var more = await SendAsync($"{page}/changes/add?add=item", $"{page}/changes/add", ("flow_id", bill.Id), ("direction", "more"), ("percent_bp", "25"));
        using var less = await SendAsync($"{page}/changes/add?add=spending", $"{page}/changes/add", ("direction", "less"), ("percent_bp", "7.5%"));
        using var down = await SendAsync($"{page}/changes/add?add=rates", $"{page}/changes/add", ("direction", "down"), ("delta_bp", "0.25"));
        using var both = await SendAsync($"{page}/changes/add?add=item", $"{page}/changes/add", ("percent_bp", "5"), ("amount_cents", "120"));
        using var minus = await SendAsync($"{page}/changes/add?add=item", $"{page}/changes/add", ("percent_bp", "-5"));
        using var over = await SendAsync($"{page}/changes/add?add=item", $"{page}/changes/add", ("direction", "less"), ("percent_bp", "101"));

        var changes = (await api.GetScenarioAsync(scenario.Id, Ct)).Changes;
        Assert.Equal(3, changes.Count);
        Assert.Equal((12_500, 9_250, -25), (changes[0].ChangeFlow.PercentBp, changes[1].ChangeSpending.PercentBp, changes[2].ShiftRates.DeltaBp));
        Assert.Contains("Enter a percentage or a new amount, not both.", await both.ReadHtmlAsync());
        Assert.Contains("Leave out the minus sign, and choose which way it goes.", await minus.ReadHtmlAsync());
        Assert.Contains("go down by more than 100%.", await over.ReadHtmlAsync());
        var words = Words(await browser.ReadPageAsync(page));
        Assert.Contains("Internet 25% more", words);
        Assert.Contains("$100.00 becomes $125.00.", words);
        Assert.Contains("7.5% less on all spending", words);
        Assert.Contains("rates down 0.25 percentage points", words);
    }

    [Fact]
    public async Task Changes_are_moved_and_removed()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Two", Rates(50), Buy("Holiday", 500_000));
        var (page, first) = ($"/prospera/whatif/{scenario.Id}", scenario.Changes[0].Id);
        var html = await browser.ReadPageAsync($"{page}?years=10");
        Assert.Contains($"{first}/save", html);
        var own = await browser.ReadPageAsync($"{page}/changes/{first}/save");
        Assert.DoesNotContain($"{first}/up", own);
        Assert.Contains("Move down", own);

        using var moved = await SendAsync($"{page}/changes/{first}/save?years=10", $"{page}/changes/{first}/down");
        Assert.Equal($"{page}?years=10", moved.Headers.Location!.OriginalString);
        Assert.Equal(first, (await api.GetScenarioAsync(scenario.Id, Ct)).Changes[1].Id);

        using var removed = await SendAsync(page, $"{page}/changes/{first}/remove");
        Assert.Equal("Holiday", Assert.Single((await api.GetScenarioAsync(scenario.Id, Ct)).Changes).OneOff.Name);
    }

    [Fact]
    public async Task A_what_if_is_named_renamed_copied_and_deleted()
    {
        await FurnishAsync();
        using var added = await SendAsync("/prospera/whatif", "/prospera/whatif/add", ("name", "Rates rise"), ("note", "If the bank does"));
        var page = added.Headers.Location!.OriginalString;
        Assert.Contains("If the bank does", await browser.ReadPageAsync(page));

        using var renamed = await SendAsync(page, $"{page}/rename", ("name", "Rates rise a lot"));
        using var copied = await SendAsync(page, $"{page}/copy");
        Assert.Contains("Copy of Rates rise a lot", await browser.ReadPageAsync(copied.Headers.Location!.OriginalString));

        using var deleted = await SendAsync(page, $"{page}/delete");
        Assert.Equal("/prospera/whatif", deleted.Headers.Location!.OriginalString);
        Assert.Equal("Copy of Rates rise a lot", Assert.Single(await api.ListScenariosAsync(Ct)).Name);
    }

    [Fact]
    public async Task Comparison_table_matches_the_api()
    {
        await FurnishAsync();
        var (rates, holiday) = (await ScenarioAsync("Rates rise", Rates(50)), await ScenarioAsync("Holiday", Buy("Holiday", 2_000_000)));

        var words = Words(await browser.ReadPageAsync($"/prospera/whatif?with={rates.Id}&with={holiday.Id}&together=true&years=5"));

        var expected = await api.CompareScenariosAsync(new()
        {
            Years = 5, Combinations = { new Combination { ScenarioIds = { rates.Id } }, new Combination { ScenarioIds = { holiday.Id } }, new Combination { ScenarioIds = { rates.Id, holiday.Id } } },
        }, Ct);
        var html = await browser.ReadPageAsync($"/prospera/whatif?with={rates.Id}&with={holiday.Id}&together=true&years=5");
        foreach (var (name, result) in new[] { "Rates rise", "Holiday", "Both together" }.Zip(expected.Combinations))
        {
            var (summary, difference) = (result.Summary, result.Summary.NetWorthDifferenceCents);
            var row = Row(html, name);
            Assert.Contains($"{MoneyText.Dollars(summary.LowestCashCents)} on {DayText.Short(summary.LowestCashOn)}", row);
            Assert.Contains($"{(difference < 0 ? "Down" : "Up")} {MoneyText.Dollars(Math.Abs(difference))}", row);
            // What the table no longer has is in the words.
            Assert.Contains($"Net worth would be {MoneyText.Dollars(summary.EndNetWorthCents)} , and interest charged {MoneyText.Dollars(summary.InterestChargedCents)} .", words);
        }

        Assert.Contains(MoneyText.Dollars(expected.Baseline.Summary.EndNetWorthCents), Row(html, "Today's plan"));
        Assert.Contains("Not financial or tax advice.", words);
    }

    /// <summary>The words of one row of the comparison.</summary>
    private static string Row(string html, string name) =>
        Regex.Matches(Regex.Match(html, "id=\"against\".*?</table>", RegexOptions.Singleline).Value, "<tr>.*?</tr>", RegexOptions.Singleline)
            .Select(r => Words(r.Value)).Single(r => r.Trim().StartsWith(name + " ", StringComparison.Ordinal));

    /// <summary>A page without what is folded away.</summary>
    private static string Unfolded(string html) => Words(Regex.Replace(html, "<details.*?</details>", "", RegexOptions.Singleline));

    [Fact]
    public async Task Graphs_come_before_the_words_and_the_words_are_folded_away()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Rates rise", Rates(50));

        var html = await browser.ReadPageAsync("/prospera/whatif");

        string[] order = ["id=\"cash-compare-wide\"", "id=\"pick\"", "id=\"against\"", "<summary>More about Rates rise</summary>"];
        var at = order.Select(each => html.IndexOf(each, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, at);
        Assert.Equal(at.Order(), at);
        Assert.DoesNotContain("The least cash you'd have is", Unfolded(html));
        Assert.Contains("The least cash you'd have is", Words(html));
        Assert.DoesNotContain("compare it with carrying on", html);
        // What it changes is for its own page.
        Assert.DoesNotContain("rates up 0.5", Unfolded(html));
        Assert.Contains("id=\"compare-wide\"", await browser.ReadPageAsync("/prospera/whatif?show=worth"));
        Assert.Contains($"href=\"/prospera/whatif/{scenario.Id}\"", html);
    }

    [Fact]
    public async Task The_first_three_are_compared_until_none_is_chosen()
    {
        await FurnishAsync();
        for (var i = 1; i <= 4; i++) await ScenarioAsync($"Rates {i}", Rates(i * 25));

        var first = await browser.ReadPageAsync("/prospera/whatif");
        foreach (var name in new[] { "Rates 1", "Rates 2", "Rates 3" }) Assert.Contains($"<summary>More about {name}</summary>", first);
        Assert.DoesNotContain("More about Rates 4", first);

        // The form says it has chosen, so nothing ticked is nothing.
        Assert.Matches("<input type=\"hidden\" name=\"chosen\" value=\"true\"", first);
        var none = await browser.ReadPageAsync("/prospera/whatif?chosen=true");
        Assert.Contains("Tick a what-if and press Compare", none);
        Assert.DoesNotContain("More about", none);
        Assert.DoesNotContain("<path class=\"line", none);
        Assert.DoesNotContain(" checked", none);
        // Another period keeps it that way.
        Assert.Matches("href=\"/prospera/whatif\\?years=10[^\"]*chosen=true\"", none);
    }

    [Fact]
    public async Task An_account_running_out_is_marked_outside_the_fold()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Boat", Buy("Boat", 90_000_000));

        foreach (var page in new[] { $"/prospera/whatif/{scenario.Id}", "/prospera/whatif" })
        {
            var seen = Unfolded(await browser.ReadPageAsync(page));
            Assert.Contains("Everyday runs short from 1 Mar 2027", seen);
            Assert.Contains("Cash runs out: \u2212$", seen);
        }
    }

    [Fact]
    public async Task An_account_below_zero_sooner_and_further_is_marked()
    {
        await FurnishAsync();
        // Today's plan goes below zero on the first of March; a second purchase does it sooner and deeper.
        await ItemAsync(RecurringKind.Bill, -30_000_000, "Roof");
        var scenario = await ScenarioAsync("Boat", new ScenarioChange { OneOff = new() { On = Day(2027, 1, 1), FromAccountId = everyday.Id, AmountCents = 25_000_000, Name = "Boat" } });

        var seen = Unfolded(await browser.ReadPageAsync($"/prospera/whatif?with={scenario.Id}&years=1"));

        Assert.Contains("Everyday below zero sooner, further and for longer", seen);
    }

    [Fact]
    public async Task A_change_left_out_is_marked_outside_the_fold()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Cancel", new ScenarioChange { EndFlow = new() { FlowId = bill.Id, On = Day(2027, 3, 1) } });
        using var gone = await home.DeleteRawAsync($"/prospera/v1/recurring/{bill.Id}");

        foreach (var page in new[] { $"/prospera/whatif/{scenario.Id}", "/prospera/whatif" }) Assert.Contains("1 change left out", Unfolded(await browser.ReadPageAsync(page)));
    }

    [Fact]
    public async Task A_goal_pushed_past_its_date_is_marked_outside_the_fold()
    {
        await FurnishAsync();
        // Already there on today's plan; spending nearly all of it first puts it months behind.
        await api.CreateGoalAsync(new() { Name = "Deposit", AccountId = everyday.Id, TargetCents = 19_000_000, TargetDate = Day(2027, 6, 30) }, Ct);
        var scenario = await ScenarioAsync("Boat", Buy("Boat", 19_000_000));

        foreach (var page in new[] { $"/prospera/whatif/{scenario.Id}", "/prospera/whatif" }) Assert.Contains("Deposit misses its date", Unfolded(await browser.ReadPageAsync(page)));
    }

    [Fact]
    public async Task Series_are_told_apart_without_colour()
    {
        await FurnishAsync();
        var (one, two) = (await ScenarioAsync("Rates rise", Rates(50)), await ScenarioAsync("Holiday", Buy("Holiday", 2_000_000)));

        var html = await browser.ReadPageAsync($"/prospera/whatif?with={one.Id}&with={two.Id}&together=true");

        // Each has a line of its own, which app.css dashes, the same line beside its name, and its name at the end of the line.
        foreach (var (line, name) in new[] { ("s-base", "Today's plan"), ("s-1", "Rates rise"), ("s-2", "Holiday"), ("s-3", "Both together") })
        {
            Assert.Contains($"<path class=\"line {line}\"", html);
            Assert.Contains($"<line class=\"line {line}\"", html);
            Assert.Matches($"<tspan x=\"[0-9.]+\" dy=\"12\">{Regex.Escape(name)}</tspan>", html);
        }

        var css = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Modules/Prospera/assets/css/app.css"), Ct);
        var dashes = new[] { "s-base", "s-1", "s-2", "s-3" }.Select(s => Regex.Match(css, $@"\.chart \.line\.{s}, [^{{]*\{{([^}}]*)\}}").Groups[1].Value).Select(r => string.Join(';', r.Split(';').Where(p => !p.Contains("stroke:", StringComparison.Ordinal))).Trim()).ToList();
        Assert.Equal(4, dashes.Distinct().Count());
    }

    [Fact]
    public async Task Too_many_at_once_is_refused_unless_they_are_combined()
    {
        await FurnishAsync();
        var all = new List<Scenario>();
        for (var i = 1; i <= 4; i++) all.Add(await ScenarioAsync($"Rates {i}", Rates(i * 25)));
        var query = string.Join('&', all.Select(s => $"with={s.Id}"));

        Assert.Contains("Choose up to three", await browser.ReadPageAsync($"/prospera/whatif?{query}"));
        var words = Words(await browser.ReadPageAsync($"/prospera/whatif?{query}&together=true"));

        Assert.DoesNotContain("Choose up to three", words);
        Assert.Contains("This is all 4 combined.", words);
        Assert.Contains("All together", words);
    }

    [Fact]
    public async Task Left_out_changes_are_listed_with_reasons()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Cancel", new ScenarioChange { EndFlow = new() { FlowId = bill.Id, On = Day(2027, 3, 1) } });
        using var gone = await home.DeleteRawAsync($"/prospera/v1/recurring/{bill.Id}");
        var left = Assert.Single((await api.RunForecastAsync(new() { ScenarioIds = { scenario.Id } }, Ct)).LeftOut);

        foreach (var page in new[] { $"/prospera/whatif/{scenario.Id}", $"/prospera/whatif?with={scenario.Id}" })
        {
            Assert.Contains($"One change isn't in these figures: {left.Summary}: {left.Reason}", Words(await browser.ReadPageAsync(page)));
        }
    }

    [Fact]
    public async Task Rates_that_an_assumption_replaces_are_named()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Poor years", new ScenarioChange { SetAssumption = new() { Assumption = AssumptionKey.SharesGrowth, ValueBp = -200 } });

        var words = Words(await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}"));

        Assert.Contains("Index fund: \u22122% a year, not 7%", words);
        Assert.Contains("worse off", words);
    }

    [Fact]
    public async Task Running_out_of_cash_is_said_in_words()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Boat", Buy("Boat", 90_000_000));

        var words = Words(await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}"));

        Assert.Contains("Runs short Your cash would run out, reaching \u2212$", words);
        Assert.Contains("Everyday goes below zero", words);
        Assert.Matches(@"Runs short Everyday would go below zero from 1 Mar 2027, down to \u2212\$[0-9,]+ on ", words);
        Assert.Contains("Runs short Everyday", Words(await browser.ReadPageAsync($"/prospera/whatif?with={scenario.Id}")));
        var events = $"/prospera/forecast/events?whatif={scenario.Id}&from=2027-03-01&to=2027-03-01";
        Assert.Contains("Boat", Words(await browser.ReadPageAsync(events + "&figure=MoneyOut")));
        Assert.Contains($"href=\"/prospera/whatif/{scenario.Id}\"", await browser.ReadPageAsync(events));
    }

    [Fact]
    public async Task What_is_missing_is_asked_for_first()
    {
        await home.AddAsync(opening: 100_000);

        Assert.Contains("You have no loans here yet.", await browser.ReadPageAsync("/prospera/whatif/new?start=mortgage"));
        Assert.Contains("This needs the salary behind one of your regular incomes.", await browser.ReadPageAsync("/prospera/whatif/new?start=job"));
        using var missing = await browser.GetAsync($"/prospera/whatif/{Guid.NewGuid()}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task The_least_cash_has_its_date_and_the_interest_leads_to_its_charges()
    {
        await FurnishAsync();
        var scenario = await ScenarioAsync("Boat", Buy("Boat", 10_000_000), Rates(100));
        var result = (await api.CompareScenariosAsync(new() { Years = 1, Combinations = { new Combination { ScenarioIds = { scenario.Id } } } }, Ct)).Combinations.Single();
        var (cash, on) = (MoneyText.Dollars(result.Summary.LowestCashCents), DayText.Short(result.Summary.LowestCashOn));

        var html = await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}?years=1");

        Assert.Contains($"The least cash you'd have is {cash}, on {on}: ", Words(html));
        Assert.Contains($"{cash} on {on}", Words(await browser.ReadPageAsync($"/prospera/whatif?with={scenario.Id}&years=1")));
        var link = Regex.Match(html, "<a [^>]*href=\"(?<href>/prospera/forecast/events[^\"]*InterestCharged[^\"]*)\">(?<text>[^<]*)</a>");
        Assert.Contains(MoneyText.Dollars(result.Summary.InterestChargedCents), link.Groups["text"].Value);
        Assert.Contains($"They add up to {MoneyText.Format(-result.Summary.InterestChargedCents, plus: true)}", Words(await browser.ReadPageAsync(WebUtility.HtmlDecode(link.Groups["href"].Value))));
    }

    [Fact]
    public async Task Only_loans_with_their_terms_entered_can_be_chosen()
    {
        await FurnishAsync();
        var bare = home.NewAccount(AccountKind.CarLoan, -1_000_000);
        (bare.Name, bare.Source) = ("Car loan", BalanceSource.Transactions);
        var id = (await home.AddAsync(bare)).Id;
        var scenario = await ScenarioAsync("Any");

        foreach (var kind in new[] { "repayment", "interest-only", "refinance", "rate" })
        {
            var html = await browser.ReadPageAsync($"/prospera/whatif/{scenario.Id}/changes/add?add={kind}");
            Assert.Contains($"value=\"{loan.Id}\"", html);
            Assert.DoesNotContain($"value=\"{id}\"", html);
        }
    }

    [Fact]
    public async Task A_bonus_is_added_as_a_pay_that_comes_once()
    {
        await FurnishAsync();
        var page = $"/prospera/whatif/{(await ScenarioAsync("Bonus year")).Id}";
        using var made = await SendAsync($"{page}/changes/add?add=new-pay", $"{page}/changes/add",
            ("name", "Bonus"), ("gross_yearly_cents", "10,000"), ("frequency", "Once"), ("first", "2027-03-15"));
        Assert.Equal(HttpStatusCode.Redirect, made.StatusCode);

        var words = Words(await browser.ReadPageAsync(page));

        Assert.Contains("Add Bonus: $10,000 once", words);
        Assert.Contains($"Before tax, to {home.Alex.DisplayName} on 15 Mar 2027", words);
    }
}
