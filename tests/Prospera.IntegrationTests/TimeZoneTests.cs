using System.Net.Http.Json;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

public class TimeZoneTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>21:00 on 25 December at home, in Brisbane, and 01:00 on the 26th in Kiritimati.</summary>
    private const string Evening = "2026-12-25T11:00:00Z";
    /// <summary>Half an hour into 26 December at home, and still the 25th in Pago Pago.</summary>
    private const string AfterMidnight = "2026-12-25T14:30:00Z";
    private const string Ahead = "Pacific/Kiritimati", Behind = "Pacific/Pago_Pago";
    private static readonly Google.Type.Date Today = Day(2026, 12, 25), Tomorrow = Day(2026, 12, 26);

    /// <summary>A household in Brisbane with $5,000.00 and three things due on 25 December: rent out, pay in, and a loan repayment.</summary>
    private sealed class Scene : IAsyncDisposable
    {
        public required SetClock Clock { get; init; }
        public required ProsperaFactory Host { get; init; }
        public required Household Home { get; init; }
        public required string Subject { get; init; }
        public required ProsperaApiClient Api { get; init; }
        public required Account Everyday { get; init; }
        public required Account Loan { get; init; }
        public required Category Housing { get; init; }
        public required Category Salary { get; init; }
        public required RecurringItem Rent { get; init; }

        public void ReachMidnight() => Clock.Now = DateTimeOffset.Parse(AfterMidnight, System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Enters what pays one of the three, and gives the side in the everyday account.</summary>
        public async Task<Transaction> EnterAsync(string what, Google.Type.Date on)
        {
            if (what == "Pay") return await Home.SpendAsync(Everyday, on, 3_000_00, "PAY", Salary.Id);
            if (what == "Rent") return await Home.SpendAsync(Everyday, on, -1_000_00, "RENT", Housing.Id);
            var (left, arrived) = (await Home.SpendAsync(Everyday, on, -2_000_00, "REPAY"), await Home.SpendAsync(Loan, on, 2_000_00, "RECEIVED"));
            await Api.LinkTransferAsync(new() { OutId = left.Id, InId = arrived.Id }, Ct);
            return left;
        }

        public async Task<Occurrence> OccurrenceAsync(string name) =>
            (await Api.ListOccurrencesAsync(new() { From = Today, To = Today }, Ct)).Single(o => o.Name == name);

        /// <summary>Every figure that a payment or its occurrence is in, apart from what is told of an entry that doesn't count yet.</summary>
        public async Task<string> FiguresAsync()
        {
            var said = new List<string>();
            foreach (var budget in await Api.ListBudgetsAsync(Ct))
            {
                var period = await Api.GetBudgetPeriodAsync(new() { BudgetId = budget.Id, View = BudgetView.Week }, Ct);
                foreach (var due in period.SafeToSpend.Scheduled.Concat(period.SafeToSpend.Awaited).Concat(period.SafeToSpend.Missed)) due.EnteredOn = null;
                said.Add(period.SafeToSpend.ToString());
                said.AddRange(period.Envelopes.Select(e => $"{e.Name} {e.LeftCents} {e.SpentCents} {e.OverCents}"));
            }

            said.AddRange((await Api.ListAccountShortfallsAsync(Ct)).Select(s => s.ToString()));
            said.Add((await Api.GetNetWorthAsync(Ct)).ToString());
            said.Add((await Api.RunForecastAsync(new(), Ct)).ToString());
            foreach (var due in (await Api.GetFlowAsync(new() { Period = FlowPeriod.Month, IncludePlanned = true }, Ct)).Planned.Movements.SelectMany(m => m.Dues)) said.Add($"{due.Name} {due.Due} {due.State} {due.ActualCents}");
            return string.Join('\n', said);
        }

        public async Task<long> SafeAsync() => (await Api.GetBudgetPeriodAsync(new() { BudgetId = BudgetEntity.JointId.ToString(), View = BudgetView.Week }, Ct)).SafeToSpend.SafeCents;

        /// <summary>The pages, for someone else of the household who is somewhere else.</summary>
        public async Task<HttpClient> BrowserAsync(ProsperaFixture fixture, string? zone)
        {
            var subject = ProsperaFixture.NewSubject("kim");
            using var api = await fixture.ApiClientAsync(Host, Server.Auth.ProsperaRoles.Member, subject);
            await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = subject });
            if (zone is not null) await SetZoneAsync(api, zone);
            return await ProsperaFixture.PageClientAsync(Host, subject);
        }

        public async ValueTask DisposeAsync()
        {
            Home.Dispose();
            await Host.DisposeAsync();
        }
    }

    private static async Task SetZoneAsync(HttpClient client, string zone) =>
        (await client.PatchAsJsonAsync("/v1/time-zone", new { chosen = zone }, Ct)).EnsureSuccessStatusCode();

    /// <param name="now">What the time is, in UTC.</param>
    /// <param name="zone">Where Alex is; null for at home.</param>
    private async Task<Scene> SceneAsync(string now = Evening, string? zone = Ahead)
    {
        var (clock, subject) = (new SetClock(now), ProsperaFixture.NewSubject());
        var host = fixture.OnNewDatabase(now: clock);
        var home = await CreateAsync(fixture, host, subject);
        if (zone is not null) await SetZoneAsync(home.Client, zone);
        var api = new ProsperaApiClient(home.Client);
        var everyday = await home.AddAsync(home.NewJointAccount(opening: 5_000_00));
        var asked = home.NewJointAccount(AccountKind.Mortgage, -300_000_00);
        asked.Source = BalanceSource.Transactions;
        var loan = await home.AddAsync(asked);
        var (housing, salary) = (await home.AddCategoryAsync(), await home.AddCategoryAsync(CategoryKind.Income));
        foreach (var budget in await api.ListBudgetsAsync(Ct)) await api.UpdateBudgetAsync(new() { Id = budget.Id, StartWeek = Day(2026, 11, 2), Version = budget.Version }, Ct);
        await api.CreateEnvelopeAsync(new() { BudgetId = BudgetEntity.JointId.ToString(), Name = "Housing", Kind = EnvelopeKind.SetAside, WeeklyCents = 250_00, OpeningCents = 1_000_00, StartWeek = Day(2026, 11, 2), CategoryIds = { housing.Id } }, Ct);
        var rent = await api.CreateRecurringItemAsync(new() { Name = "Rent", Kind = RecurringKind.Bill, AccountId = everyday.Id, CategoryId = housing.Id, AmountCents = -1_000_00, Frequency = Frequency.Monthly, FirstDue = Today, MatchText = "RENT" }, Ct);
        await api.CreateRecurringItemAsync(new() { Name = "Pay", Kind = RecurringKind.Income, AccountId = everyday.Id, CategoryId = salary.Id, AmountCents = 3_000_00, Frequency = Frequency.Fortnightly, FirstDue = Today, MatchText = "PAY" }, Ct);
        await api.CreateRecurringItemAsync(new() { Name = "Repay", Kind = RecurringKind.Transfer, AccountId = everyday.Id, OtherAccountId = loan.Id, AmountCents = -2_000_00, Frequency = Frequency.Monthly, FirstDue = Today, MatchText = "REPAY" }, Ct);
        // Recent enough for the budget to be sure of itself.
        await home.SpendAsync(everyday, Today, -10_00, "Corner store", housing.Id);
        return new() { Clock = clock, Host = host, Home = home, Subject = subject, Api = api, Everyday = everyday, Loan = loan, Housing = housing, Salary = salary, Rent = rent };
    }

    [Theory]
    [InlineData("Rent", 0)]
    [InlineData("Repay", 0)]
    [InlineData("Pay", 3_000_00)] // It counts once it's here, which is what the new day brings.
    public async Task What_is_entered_for_tomorrow_moves_no_figure_until_home_reaches_it(string what, long more)
    {
        await using var scene = await SceneAsync();
        var (before, safe) = (await scene.FiguresAsync(), await scene.SafeAsync());

        var entered = await scene.EnterAsync(what, Tomorrow);

        Assert.Equal(before, await scene.FiguresAsync());
        var due = await scene.OccurrenceAsync(what);
        Assert.Equal((OccurrenceState.Due, "", Tomorrow), (due.State, due.TransactionId, due.EnteredOn));

        scene.ReachMidnight();

        due = await scene.OccurrenceAsync(what);
        Assert.Equal((OccurrenceState.Paid, entered.Id, null), (due.State, due.TransactionId, due.EnteredOn));
        Assert.Equal(safe + more, await scene.SafeAsync());
    }

    [Fact]
    public async Task A_payment_chosen_by_hand_is_kept_and_counts_from_its_date()
    {
        await using var scene = await SceneAsync();
        var paid = await scene.Home.SpendAsync(scene.Everyday, Tomorrow, -950_00, "SOMETHING ELSE", scene.Housing.Id);
        var before = await scene.FiguresAsync();

        await scene.Api.MatchOccurrenceAsync(new() { Id = scene.Rent.Id, Due = Today, TransactionId = paid.Id }, Ct);

        var due = await scene.OccurrenceAsync("Rent");
        Assert.Equal((OccurrenceState.Due, true, Tomorrow), (due.State, due.Corrected, due.EnteredOn));
        Assert.Equal(before, await scene.FiguresAsync());
        scene.ReachMidnight();
        due = await scene.OccurrenceAsync("Rent");
        Assert.Equal((OccurrenceState.Paid, true, paid.Id, -950_00), (due.State, due.Corrected, due.TransactionId, due.ActualCents));
    }

    [Theory]
    [InlineData(Evening, null, 25)]
    [InlineData(Evening, Ahead, 26)]
    [InlineData(Evening, Behind, 25)]
    [InlineData(AfterMidnight, Behind, 26)]
    public async Task A_date_is_taken_up_to_the_later_of_theirs_and_homes(string now, string? zone, int latest)
    {
        await using var scene = await SceneAsync(now, zone);

        Assert.Equal(latest, (await scene.Home.SpendAsync(scene.Everyday, Day(2026, 12, latest), -1_00)).Date.Day);

        var refused = await Assert.ThrowsAsync<Foyer.ApiValidationException>(() => scene.Api.CreateTransactionAsync(new() { AccountId = scene.Everyday.Id, Date = Day(2026, 12, latest + 1), AmountCents = -1_00, Description = "Later" }, Ct));
        Assert.Contains("date", refused.Fields.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Each_person_gets_their_own_words_and_the_same_figures_whoever_asks_first(bool homeFirst)
    {
        await using var scene = await SceneAsync(zone: null);
        using var atHome = await scene.BrowserAsync(fixture, null);
        using var ahead = await scene.BrowserAsync(fixture, Ahead);
        async Task<(string Bills, string Look, string Week, string Overview)> ReadAsync(HttpClient browser) => (
            Pages.Words(await browser.ReadPageAsync("/prospera/recurring")), Pages.Words(await browser.ReadPageAsync("/prospera/attention")),
            Pages.Words(await browser.ReadPageAsync("/prospera/week")), Pages.Words(await browser.ReadPageAsync("/prospera/overview")));

        var first = await ReadAsync(homeFirst ? atHome : ahead);
        var second = await ReadAsync(homeFirst ? ahead : atHome);
        var (home, away) = homeFirst ? (first, second) : (second, first);

        Assert.Contains("Due today", home.Bills, StringComparison.Ordinal);
        Assert.DoesNotContain("Late", home.Bills, StringComparison.Ordinal);
        Assert.Contains("Late, 1 day", away.Bills, StringComparison.Ordinal);
        Assert.DoesNotContain("Due today", away.Bills, StringComparison.Ordinal);
        Assert.DoesNotContain("Rent hasn't been seen", home.Look, StringComparison.Ordinal);
        Assert.Contains("Rent hasn't been seen", away.Look, StringComparison.Ordinal);
        Assert.DoesNotContain("Late,", home.Week, StringComparison.Ordinal);
        Assert.Contains("Late, 1 day", away.Week, StringComparison.Ordinal);
        Assert.Contains("Pay is due today. It counts once it's here.", home.Week, StringComparison.Ordinal);
        Assert.Contains("Pay is due on Fri 25 Dec. It counts once it's here.", away.Week, StringComparison.Ordinal);
        var figure = MoneyText.Format(await scene.SafeAsync());
        foreach (var page in new[] { home.Week, away.Week, home.Overview, away.Overview }) Assert.Contains(figure, page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Home_says_late_and_it_is_still_the_day_for_them()
    {
        await using var scene = await SceneAsync(AfterMidnight, null);
        using var atHome = await scene.BrowserAsync(fixture, null);
        using var behind = await scene.BrowserAsync(fixture, Behind);

        var (home, away) = (Pages.Words(await atHome.ReadPageAsync("/prospera/recurring")), Pages.Words(await behind.ReadPageAsync("/prospera/recurring")));

        Assert.Contains("Late, 1 day", home, StringComparison.Ordinal);
        Assert.Contains("Due today", away, StringComparison.Ordinal);
        Assert.DoesNotContain("Late", away, StringComparison.Ordinal);
        Assert.Contains("Rent hasn't been seen", Pages.Words(await atHome.ReadPageAsync("/prospera/attention")), StringComparison.Ordinal);
        Assert.DoesNotContain("Rent hasn't been seen", Pages.Words(await behind.ReadPageAsync("/prospera/attention")), StringComparison.Ordinal);
        var flow = Pages.Words(await behind.ReadPageAsync("/prospera/flow?period=month&view=planned"));
        Assert.DoesNotContain("day late", flow, StringComparison.Ordinal);
        Assert.Contains("Due today", flow, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_is_entered_already_says_so_instead_of_due_or_late()
    {
        await using var scene = await SceneAsync();
        await scene.EnterAsync("Rent", Tomorrow);
        using var atHome = await scene.BrowserAsync(fixture, null);
        using var ahead = await scene.BrowserAsync(fixture, Ahead);

        foreach (var (browser, words) in new[] { (atHome, "Entered, counts from tomorrow"), (ahead, "Entered, counts from 26 Dec at home") })
        {
            Assert.Contains(words, Pages.Words(await browser.ReadPageAsync("/prospera/recurring")), StringComparison.Ordinal);
            Assert.Contains(words, Pages.Words(await browser.ReadPageAsync("/prospera/week")), StringComparison.Ordinal);
            Assert.DoesNotContain("Rent hasn't been seen", Pages.Words(await browser.ReadPageAsync("/prospera/attention")), StringComparison.Ordinal);
        }

        Assert.Contains("What pays it is entered for 26 Dec 2026, and counts from tomorrow.", Pages.Words(await atHome.ReadPageAsync($"/prospera/recurring/{scene.Rent.Id}/2026-12-25")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bills_own_zone_decides_its_words_for_everyone_and_no_figure()
    {
        await using var scene = await SceneAsync(zone: null);
        using var atHome = await scene.BrowserAsync(fixture, null);
        var before = await scene.FiguresAsync();
        var page = $"/prospera/recurring/{scene.Rent.Id}";
        Assert.DoesNotContain("Time zone", Pages.Words(await atHome.ReadPageAsync(page)), StringComparison.Ordinal);

        Task<HttpResponseMessage> ChooseAsync(string zone) => atHome.SendFormAsync($"{page}/edit", $"{page}/edit",
            ("name", "Rent"), ("account_id", scene.Everyday.Id), ("category_id", scene.Housing.Id), ("amount_cents", "1000"), ("frequency", "Monthly"), ("first_due", "2026-12-25"), ("match_text", "RENT"), ("time_zone", zone));
        using (var refused = await ChooseAsync("Pacific/Atlantis"))
        {
            Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            var html = await refused.Content.ReadAsStringAsync(Ct);
            Assert.Matches("""(?s)<details class="fold" open.*There is no such time zone\. Choose one from the list\.""", html);
        }

        using (var saved = await ChooseAsync(Ahead)) Assert.Equal(System.Net.HttpStatusCode.Redirect, saved.StatusCode);

        Assert.Equal(Ahead, (await scene.Api.ListRecurringItemsAsync(ct: Ct)).Single(i => i.Name == "Rent").TimeZone);
        Assert.Contains($"Time zone {Ahead}", Pages.Words(await atHome.ReadPageAsync(page)), StringComparison.Ordinal);
        Assert.Contains("Late, 1 day", Pages.Words(await atHome.ReadPageAsync("/prospera/recurring")), StringComparison.Ordinal);
        Assert.Contains("Rent hasn't been seen", Pages.Words(await atHome.ReadPageAsync("/prospera/attention")), StringComparison.Ordinal);
        Assert.Equal(before, System.Text.RegularExpressions.Regex.Replace(await scene.FiguresAsync(), $", \"timeZone\": \"{Ahead}\"", ""));
        Assert.Contains((await scene.Home.ChangesAsync(scene.Rent.Id))[0].Fields, f => f.Field == "time_zone" && f.NewValue == Ahead);
    }

    [Theory]
    [InlineData(null, "2026-12-25")]
    [InlineData(Ahead, "2026-12-26")]
    public async Task A_form_starts_with_their_date(string? zone, string date)
    {
        await using var scene = await SceneAsync(zone: null);
        using var browser = await scene.BrowserAsync(fixture, zone);

        foreach (var page in new[] { "/prospera/transactions/add", $"/prospera/accounts/{scene.Everyday.Id}/value", $"/prospera/recurring/{scene.Rent.Id}/end", "/prospera/accounts/add" })
        {
            Assert.Matches($"<input[^>]*(type=\"date\"[^>]*value=\"{date}\"|value=\"{date}\"[^>]*type=\"date\")", await browser.ReadPageAsync(page));
        }
    }

    [Fact]
    public async Task An_account_with_an_entry_for_tomorrow_closes_from_tomorrow_and_stays_at_zero()
    {
        await using var scene = await SceneAsync();
        var account = await scene.Home.AddAsync(opening: 100_00);
        await scene.Home.SpendAsync(account, Tomorrow, -100_00, "All of it");
        account = await scene.Home.AccountAsync(account.Id);
        CloseAccountRequest Closing(Google.Type.Date on) => new() { Id = account.Id, Version = account.Version, ClosedOn = on };

        // Not zero by home's clock yet, and there is something after it.
        using (var refused = await scene.Home.PostRawAsync($"/prospera/v1/accounts/{account.Id}:close", Closing(Today))) Assert.False(refused.IsSuccessStatusCode);
        await scene.Home.PostAsync<Account>($"/prospera/v1/accounts/{account.Id}:close", Closing(Tomorrow));

        var worth = await scene.Api.GetNetWorthAsync(Ct);
        scene.ReachMidnight();
        Assert.Equal(0, (await scene.Home.AccountAsync(account.Id)).BalanceCents);
        Assert.Equal(worth.Household.NetCents - 100_00, (await scene.Api.GetNetWorthAsync(Ct)).Household.NetCents);
        using var later = await scene.Home.PostRawAsync("/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Tomorrow, AmountCents = 5_00, Description = "Late" });
        Assert.False(later.IsSuccessStatusCode);
    }

    [Fact]
    public async Task An_import_with_tomorrows_date_is_taken_and_linked_and_moves_nothing_yet()
    {
        await using var scene = await SceneAsync();
        var (before, safe) = (await scene.FiguresAsync(), await scene.SafeAsync());
        async Task ImportAsync(Account account, string amount, string name)
        {
            var text = $"OFXHEADER:100\nDATA:OFXSGML\n\n<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><BANKTRANLIST>\n<STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20261226<TRNAMT>{amount}<FITID>1<NAME>{name}</STMTTRN>\n</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>\n";
            var draft = await scene.Home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "bank.ofx", Content = Google.Protobuf.ByteString.CopyFromUtf8(text) });
            var preview = await scene.Home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");
            await scene.Home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken });
        }

        await ImportAsync(scene.Everyday, "-2000.00", "REPAY");
        await ImportAsync(scene.Loan, "2000.00", "RECEIVED");

        var side = Assert.Single(await scene.Home.TransactionsAsync(scene.Everyday), t => t.Description == "REPAY");
        Assert.NotEqual("", side.TransferTransactionId);
        Assert.Equal(before, await scene.FiguresAsync());
        scene.ReachMidnight();
        Assert.Equal(OccurrenceState.Paid, (await scene.OccurrenceAsync("Repay")).State);
        Assert.Equal(safe, await scene.SafeAsync());
    }

    [Fact]
    public async Task A_card_payment_for_tomorrow_settles_nothing_until_home_reaches_it()
    {
        await using var scene = await SceneAsync();
        var card = await scene.Home.AddAsync(AccountKind.CreditCard);
        await scene.Api.SetSharingAsync(new() { Version = (await scene.Api.GetSharingAsync(Ct)).Version, Choice = new() { On = true, From = Day(2026, 11, 2) } }, Ct);
        var bought = new List<Transaction>();
        foreach (var (day, cents) in new[] { (20, -61_37L), (21, -42_19) }) bought.Add(await scene.Home.SpendAsync(card, Day(2026, 12, day), cents, $"Shop {day}", scene.Housing.Id));
        var (before, owed) = (await scene.FiguresAsync(), (await scene.Api.GetSharingAsync(Ct)).ToString());

        var (left, arrived) = (await scene.Home.SpendAsync(scene.Everyday, Tomorrow, -103_56, "OUT"), await scene.Home.SpendAsync(card, Tomorrow, 103_56, "IN"));
        await scene.Api.LinkTransferAsync(new() { OutId = left.Id, InId = arrived.Id }, Ct);

        Assert.Equal(before, await scene.FiguresAsync());
        Assert.Equal(owed, (await scene.Api.GetSharingAsync(Ct)).ToString());
        Assert.Equal("", (await scene.Home.ReadAsync(bought[0])).SettledById);
        var waiting = await scene.Api.ListCardPaymentsAsync(ct: Ct);
        Assert.Equal((0, 0), (waiting.WaitingCount, waiting.SettledCount));
        var refused = await Assert.ThrowsAnyAsync<Exception>(async () => await scene.Api.SettlePurchasesAsync(new()
        {
            Id = arrived.Id, Version = (await scene.Api.GetCardPaymentAsync(arrived.Id, false, Ct)).Version, TransactionIds = { bought.Select(b => b.Id) },
        }, Ct));
        Assert.Contains("once it counts", refused.Message, StringComparison.Ordinal);

        // Nor a purchase that isn't counted yet by a payment that is.
        var (sent, received) = (await scene.Home.SpendAsync(scene.Everyday, Today, -20_00, "OUT 2"), await scene.Home.SpendAsync(card, Today, 20_00, "IN 2"));
        await scene.Api.LinkTransferAsync(new() { OutId = sent.Id, InId = received.Id }, Ct);
        var next = await scene.Home.SpendAsync(card, Tomorrow, -20_00, "Shop 26", scene.Housing.Id);
        refused = await Assert.ThrowsAnyAsync<Exception>(async () => await scene.Api.SettlePurchasesAsync(new()
        {
            Id = received.Id, Version = (await scene.Api.GetCardPaymentAsync(received.Id, false, Ct)).Version, TransactionIds = { next.Id },
        }, Ct));
        Assert.Contains("once it counts", refused.Message, StringComparison.Ordinal);

        scene.ReachMidnight();
        // Nothing runs at midnight: it waits to be asked about, or for what arrives next.
        Assert.Contains((await scene.Api.ListCardPaymentsAsync(ct: Ct)).Waiting, w => w.Id == arrived.Id);
        await scene.Api.SettlePurchasesAsync(new() { Id = arrived.Id, Version = (await scene.Api.GetCardPaymentAsync(arrived.Id, false, Ct)).Version, TransactionIds = { bought.Select(b => b.Id) } }, Ct);
        Assert.Equal(arrived.Id, (await scene.Home.ReadAsync(bought[0])).SettledById);
    }
}
