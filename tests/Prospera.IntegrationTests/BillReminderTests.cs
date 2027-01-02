using System.Collections.Concurrent;
using System.Net.Http.Json;
using Foyer;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Recurring;
using Prospera.Server.Web;
using static Prospera.IntegrationTests.Household;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>
/// Who is told of which bill, once, and when that is taken back: Foyer's own notifier with something that listens in, and a clock of the test's. Each test has a database of its own, in Brisbane
/// at ten in the morning on Christmas Day 2026. Invented bills.
/// </summary>
public sealed class BillReminderTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private readonly SetClock clock = new("2026-12-25T00:00:00Z");
    private readonly string subject = ProsperaFixture.NewSubject();
    private readonly ConcurrentQueue<(string Subject, Notice Notice)> told = new();
    private readonly ConcurrentQueue<string> withdrawn = new();
    private ProsperaFactory host = null!;
    private Household home = null!;
    private ProsperaApiClient api = null!;
    private Account account = null!;
    private Category spending = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        host = fixture.OnNewDatabase(now: clock);
        home = await CreateAsync(fixture, host, subject);
        api = new(home.Client);
        await KnownToFoyerAsync(home.Client);
        var joint = home.NewJointAccount();
        joint.OpeningDate = Day(2022, 1, 1);
        (account, spending) = (await home.AddAsync(joint), await home.AddCategoryAsync());
    }

    public async ValueTask DisposeAsync()
    {
        home?.Dispose();
        await host.DisposeAsync();
    }

    /// <summary>Where a stop can come: before Foyer has the notice, or after.</summary>
    private enum Stop { Never, Before, After, FailsForOne, GivesUpForOne }

    private sealed class Recorder(INotifier foyer, ConcurrentQueue<(string, Notice)> told, ConcurrentQueue<string> withdrawn, Stop stop, string one, CancellationTokenSource stopping) : INotifier
    {
        public Task<IReadOnlyList<Listener>> ListenersAsync(string module, NotificationKind kind, CancellationToken ct) => foyer.ListenersAsync(module, kind, ct);

        public async Task<bool> SendOnceAsync(string module, NotificationKind kind, string subject, string about, DateTimeOffset due, Notice notice, CancellationToken ct)
        {
            if (stop == Stop.Before) throw await StoppedAsync();
            if (stop == Stop.FailsForOne && subject == one) throw new InvalidOperationException(notice.Title);
            if (stop == Stop.GivesUpForOne && subject == one) throw new TaskCanceledException(notice.Title);
            var sent = await foyer.SendOnceAsync(module, kind, subject, about, due, notice, ct);
            if (sent) told.Enqueue((subject, notice));
            return stop == Stop.After ? throw await StoppedAsync() : sent;
        }

        private async Task<Exception> StoppedAsync()
        {
            await stopping.CancelAsync();
            return new OperationCanceledException();
        }

        public Task WithdrawAsync(string module, string about, string? occasion = null, CancellationToken ct = default)
        {
            withdrawn.Enqueue(about);
            return foyer.WithdrawAsync(module, about, occasion, ct);
        }

        public Task TakenBackAsync(string module, IReadOnlyCollection<Guid>? just, CancellationToken ct) => foyer.TakenBackAsync(module, just, ct);
    }

    private async Task<int> RoundAsync(Stop stop = Stop.Never)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var scope = host.Services.CreateAsyncScope();
        var recorder = new Recorder(scope.ServiceProvider.GetRequiredService<INotifier>(), told, withdrawn, stop, subject, stopping);
        return await ActivatorUtilities.CreateInstance<BillReminders>(scope.ServiceProvider, recorder, clock).RunOnceAsync(stopping.Token);
    }

    private void At(string utc) => clock.Now = DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What was told last.</summary>
    private Notice Latest => told.Last().Notice;

    /// <summary>What Prospera has on people's lists in Foyer.</summary>
    private Task<List<string>> ListedAsync() => fixture.WithDatabaseAsync(db => db.Database.SqlQueryRaw<string>("SELECT about AS \"Value\" FROM home.notices WHERE part = 'prospera'").ToListAsync(Ct), host);

    private Task<int> RunSqlAsync(FormattableString sql) => fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlAsync(sql, Ct), host);

    /// <summary>Their first look at anything of Foyer's makes them one of its people.</summary>
    private static async Task KnownToFoyerAsync(HttpClient client) => (await client.GetAsync("/v1/time-zone", Ct)).EnsureSuccessStatusCode();

    private async Task<OccurrenceState> StateAsync(RecurringItem item) =>
        (await api.ListOccurrencesAsync(new() { From = item.FirstDue, To = item.FirstDue }, Ct)).Single(o => o.ItemId == item.Id).State;

    private void NothingLogged(params string[] words)
    {
        Assert.NotEmpty(host.Logs.Lines);
        Assert.DoesNotContain(host.Logs.Lines, l => words.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    private Task LetInAsync(string who, bool allowed) => RunSqlAsync(
        $"INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'prospera', {allowed}, now() FROM home.people WHERE subject = {who} ON CONFLICT (person_id, what) DO UPDATE SET allowed = EXCLUDED.allowed");

    private Task<RecurringItem> BillAsync(string name, Date first, long cents, Frequency frequency = Frequency.Yearly, int? remind = null, Account? from = null)
    {
        var request = new CreateRecurringItemRequest
        {
            Name = name, Kind = RecurringKind.Bill, AccountId = (from ?? account).Id, CategoryId = spending.Id, AmountCents = -cents, Frequency = frequency, FirstDue = first, MatchText = name,
        };
        if (remind is { } days) request.RemindDays = days;
        return api.CreateRecurringItemAsync(request, Ct);
    }

    /// <summary>One that nobody has added: yearly, last paid on 29 December 2025.</summary>
    private async Task<RecurringSuggestion> LikelyAsync()
    {
        foreach (var day in new[] { Day(2024, 12, 28), Day(2025, 12, 29) }) await home.SpendAsync(account, day, -900_00, "Car rego");
        return Assert.Single((await home.GetAsync<ListRecurringSuggestionsResponse>("/prospera/v1/recurring/suggestions")).Suggestions);
    }

    private async Task ChooseOwnAsync(string setting, string value) =>
        (await home.Client.PutAsJsonAsync("/v1/people/me/settings/prospera." + setting, new { value }, Ct)).EnsureSuccessStatusCode();

    /// <summary>A bill kept off someone's calendar is still a bill of theirs.</summary>
    [Fact]
    public async Task What_their_calendar_leaves_out_is_told_all_the_same()
    {
        await BillAsync("ZQINSURE", Day(2027, 1, 4), 1240_17);
        await ChooseOwnAsync("calendar_bills", "false");
        await ChooseOwnAsync("on_calendar", "false");
        await home.PutAsync<SetCalendarCategoriesResponse>("/prospera/v1/calendar-categories", new SetCalendarCategoriesRequest { HideCategoryIds = { spending.Id } });
        Assert.Equal(1, await RoundAsync());
        Assert.Contains("ZQINSURE", Latest.Title, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_first_round_is_one_notice_however_many_bills_there_are_and_the_next_has_nothing_to_say()
    {
        await BillAsync("ZQINSURE", Day(2027, 1, 14), 1240_17);
        await BillAsync("ZQRATES", Day(2027, 1, 10), 612_19, Frequency.Quarterly);
        await BillAsync("ZQRENT", Day(2026, 12, 28), 1003_23, Frequency.Monthly);
        await BillAsync("ZQWATER", Day(2026, 12, 27), 150_29, Frequency.Quarterly);
        // Too small, too often, too far off, and one that nobody is to be reminded of.
        await BillAsync("ZQSMALL", Day(2026, 12, 26), 50_00);
        await BillAsync("ZQGYM", Day(2026, 12, 26), 200_00, Frequency.Weekly);
        await BillAsync("ZQFAR", Day(2027, 1, 16), 1000_00);
        await BillAsync("ZQNEVER", Day(2026, 12, 26), 1000_00, remind: -1);

        Assert.Equal(1, await RoundAsync());

        var (to, notice) = Assert.Single(told);
        Assert.Equal((subject, "4 bills are coming up", "/prospera/recurring?show=weeks"), (to, notice.Title, notice.Path));
        Assert.Equal("ZQWATER around 27 December, $150.29; ZQRENT on 28 December, $1,003.23; ZQRATES around 10 January, $612.19; and 1 more.", notice.Body);
        Assert.Matches("^bills:[0-9a-f]{32}$", notice.About);
        Assert.Matches("^[0-9a-f]{32}$", notice.Occasion);
        Assert.Equal(notice.About, notice.Tag);

        Assert.Equal(0, await RoundAsync());
        // Nor when Foyer has forgotten what it sent, or has made two people one, and knows this one by another id.
        await RunSqlAsync($"DELETE FROM home.notifications_sent");
        Assert.Equal(0, await RoundAsync());
        Assert.Single(await ListedAsync());
        NothingLogged("ZQINSURE", "ZQRATES", "ZQRENT", "ZQWATER", "1,240.17", "612.19", "1,003.23", "150.29");
    }

    [Fact]
    public async Task One_says_its_ids_and_dates_only_beside_its_words()
    {
        var item = await BillAsync("ZQINSURE", Day(2027, 1, 14), 1240_17);
        await home.SpendAsync(account, Day(2026, 1, 12), -1180_31, "ZQINSURE");

        Assert.Equal(1, await RoundAsync());

        Assert.Equal(("ZQINSURE is due around 14 January", "$1,240.17. It was $1,180.31 last time, on 12 January 2026.", $"/prospera/recurring/{item.Id}/2027-01-14"), (Latest.Title, Latest.Body, Latest.Path));
        var about = $"bill:{Guid.Parse(item.Id):N}";
        Assert.Equal((about, about, "2027-01-14 Early"), (Latest.About, Latest.Tag, Latest.Occasion));

        // Three days before it's said again, in place of the first.
        At("2027-01-11T00:00:00Z");
        Assert.Equal(1, await RoundAsync());
        Assert.Equal((about, "2027-01-14 Last"), (Latest.Tag, Latest.Occasion));
        Assert.Equal(0, await RoundAsync());
        Assert.Equal([about], await ListedAsync());
        NothingLogged("ZQINSURE", "1,240.17", "1,180.31");
    }

    [Fact]
    public async Task Two_at_once_tell_it_once()
    {
        for (var i = 0; i < 4; i++) await BillAsync($"Bill {i}", Day(2027, 1, 4 + i), 700_00);

        var sent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => RoundAsync(), Ct)));

        Assert.Equal(1, sent.Sum());
        Assert.Equal("4 bills are coming up", Assert.Single(told).Notice.Title);
        Assert.Equal(0, await RoundAsync());
        Assert.Equal(4, await fixture.WithDatabaseAsync(db => db.BillReminders.CountAsync(r => r.At != null, Ct), host));
    }

    [Fact]
    public async Task A_stop_half_way_tells_nothing_twice_and_loses_nothing()
    {
        var (first, second) = (await BillAsync("Insurance", Day(2027, 1, 14), 1240_00), await BillAsync("Rates", Day(2027, 1, 10), 612_00, Frequency.Quarterly));
        await Assert.ThrowsAsync<OperationCanceledException>(() => RoundAsync(Stop.Before));
        Assert.Empty(told);

        await Assert.ThrowsAsync<OperationCanceledException>(() => RoundAsync(Stop.After));
        Assert.Equal("2 bills are coming up", Assert.Single(told).Notice.Title);

        // One of them is done with before the next round, and another has come up: only that one is news.
        await api.SkipOccurrenceAsync(new() { Id = second.Id, Due = second.FirstDue }, Ct);
        await BillAsync("Water", Day(2027, 1, 8), 800_00, Frequency.Quarterly);
        Assert.Equal(1, await RoundAsync());
        Assert.Equal("Water is due around 8 January", Latest.Title);
        Assert.Equal(0, await RoundAsync());

        // The one they were told of together goes once both are.
        Assert.Equal(2, (await ListedAsync()).Count);
        await api.SkipOccurrenceAsync(new() { Id = first.Id, Due = first.FirstDue }, Ct);
        await RoundAsync();
        Assert.Single(await ListedAsync());
    }

    [Theory]
    [InlineData("paid")]
    [InlineData("skipped")]
    [InlineData("ended")]
    [InlineData("deleted")]
    [InlineData("closed")]
    [InlineData("past")]
    public async Task What_is_dealt_with_is_taken_back(string how)
    {
        var item = await BillAsync("Rent", Day(2026, 11, 28), 1000_00, Frequency.Monthly);
        Assert.Equal(1, await RoundAsync());
        Assert.Single(await ListedAsync());

        switch (how)
        {
            case "paid": await home.SpendAsync(account, Day(2026, 12, 25), -1000_00, "Rent"); break;
            case "skipped": await api.SkipOccurrenceAsync(new() { Id = item.Id, Due = Day(2026, 12, 28) }, Ct); break;
            case "ended": await api.EndRecurringItemAsync(new() { Id = item.Id, Version = item.Version, LastDue = Day(2026, 11, 28) }, Ct); break;
            case "deleted": await api.DeleteRecurringItemAsync(item.Id, Ct); break;
            case "closed": await home.CloseAsync(await home.AccountAsync(account.Id)); break;
            default: At("2026-12-30T00:00:00Z"); break;
        }

        Assert.Equal(0, await RoundAsync());
        Assert.Equal($"bill:{Guid.Parse(item.Id):N}", Assert.Single(withdrawn));
        Assert.Empty(await ListedAsync());
        await RoundAsync();
        Assert.Single(withdrawn);
    }

    [Fact]
    public async Task A_date_that_is_skipped_goes_though_another_of_the_same_bill_is_still_to_come()
    {
        var item = await BillAsync("Cleaner", Day(2026, 12, 28), 90_00, Frequency.Weekly, remind: 7);
        Assert.Equal(1, await RoundAsync());
        // The next one has its turn once this one is past.
        At("2026-12-28T00:00:00Z");
        Assert.Equal(0, await RoundAsync());
        At("2026-12-29T00:00:00Z");
        Assert.Equal(1, await RoundAsync());
        Assert.Equal("2027-01-04 Once", Latest.Occasion);

        await api.SkipOccurrenceAsync(new() { Id = item.Id, Due = Day(2027, 1, 4) }, Ct);
        await RoundAsync();

        Assert.Empty(await ListedAsync());
    }

    [Fact]
    public async Task One_paid_early_is_asked_about_and_not_said_to_be_due()
    {
        At("2026-12-24T00:00:00Z");
        var item = await BillAsync("ZQINSURE", Day(2027, 1, 14), 1240_17);
        Assert.Equal(1, await RoundAsync());
        Assert.Equal("ZQINSURE is due around 14 January", Latest.Title);

        At("2026-12-27T00:00:00Z");
        var paid = await home.SpendAsync(account, Day(2026, 12, 27), -1240_17, "ZQINSURE 0042");
        Assert.Equal(1, await RoundAsync());

        Assert.Equal(("ZQINSURE: was this it, on 27 December?", $"/prospera/recurring/{item.Id}/2027-01-14?was={paid.Id}", "2027-01-14 Asked"), (Latest.Title, Latest.Path, Latest.Occasion));
        Assert.Single(withdrawn);
        Assert.Single(await ListedAsync());
        // Nothing is linked by it.
        Assert.Equal(OccurrenceState.Due, await StateAsync(item));
        Assert.Equal(0, await RoundAsync());

        await api.MatchOccurrenceAsync(new() { Id = item.Id, Due = item.FirstDue, TransactionId = paid.Id }, Ct);
        Assert.Equal(0, await RoundAsync());
        Assert.Empty(await ListedAsync());
        At("2027-01-11T00:00:00Z");
        Assert.Equal(0, await RoundAsync());
        NothingLogged("ZQINSURE", "1,240.17");
    }

    [Fact]
    public async Task Asked_and_left_at_that_it_is_said_once_more_shortly_before()
    {
        var item = await BillAsync("Insurance", Day(2027, 1, 14), 1240_00);
        var paid = await home.SpendAsync(account, Day(2026, 12, 24), -1240_00, "Insurance");
        Assert.Equal(1, await RoundAsync());
        Assert.Equal(("Insurance: was this it, on 24 December?", "2027-01-14 Asked"), (Latest.Title, Latest.Occasion));
        At("2027-01-10T00:00:00Z");
        Assert.Equal(0, await RoundAsync());

        At("2027-01-11T00:00:00Z");
        // A stop just then has it said in the same words.
        await Assert.ThrowsAsync<OperationCanceledException>(() => RoundAsync(Stop.Before));
        Assert.Equal(1, await RoundAsync());
        Assert.Equal(("Insurance is due around 14 January", "Unless the payment on 24 December was for it.", $"/prospera/recurring/{item.Id}/2027-01-14?was={paid.Id}", "2027-01-14 AskedLast"),
            (Latest.Title, Latest.Body, Latest.Path, Latest.Occasion));
        // In place of the question.
        Assert.Single(await ListedAsync());

        foreach (var day in new[] { 11, 12, 14 })
        {
            At($"2027-01-{day}T01:00:00Z");
            Assert.Equal(0, await RoundAsync());
        }

        await api.MatchOccurrenceAsync(new() { Id = item.Id, Due = item.FirstDue, TransactionId = paid.Id }, Ct);
        Assert.Equal(0, await RoundAsync());
        Assert.Empty(await ListedAsync());
    }

    /// <summary>One told of only shortly before, with another payment of the company's a week earlier.</summary>
    [Fact]
    public async Task Shortly_before_it_is_said_to_be_due_though_nobody_was_asked()
    {
        var item = await BillAsync("Insurance", Day(2027, 1, 14), 240_00);
        At("2027-01-10T00:00:00Z");
        var paid = await home.SpendAsync(account, Day(2027, 1, 5), -240_00, "Insurance");
        Assert.Equal(0, await RoundAsync());

        At("2027-01-11T00:00:00Z");
        Assert.Equal(1, await RoundAsync());
        Assert.Equal(("Insurance is due around 14 January", "Unless the payment on 5 January was for it.", $"/prospera/recurring/{item.Id}/2027-01-14?was={paid.Id}"), (Latest.Title, Latest.Body, Latest.Path));

        foreach (var day in new[] { 12, 14 })
        {
            At($"2027-01-{day}T00:00:00Z");
            Assert.Equal(0, await RoundAsync());
        }
    }

    /// <summary>One told of once, three weeks ahead, has its last word all the same when that was taken back for a question.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Told_of_once_and_asked_about_it_is_said_to_be_due_shortly_before(bool linked)
    {
        At("2026-12-24T00:00:00Z");
        var item = await BillAsync("Insurance", Day(2027, 1, 14), 1240_00, remind: 21);
        Assert.Equal(1, await RoundAsync());
        Assert.Equal(("Insurance is due around 14 January", "2027-01-14 Once"), (Latest.Title, Latest.Occasion));

        At("2026-12-27T00:00:00Z");
        var paid = await home.SpendAsync(account, Day(2026, 12, 27), -1240_00, "Insurance");
        Assert.Equal(1, await RoundAsync());
        Assert.Equal("Insurance: was this it, on 27 December?", Latest.Title);
        Assert.Single(await ListedAsync());
        if (linked) await api.MatchOccurrenceAsync(new() { Id = item.Id, Due = item.FirstDue, TransactionId = paid.Id }, Ct);
        At("2027-01-10T00:00:00Z");
        Assert.Equal(0, await RoundAsync());

        At("2027-01-11T00:00:00Z");
        Assert.Equal(linked ? 0 : 1, await RoundAsync());
        if (!linked) Assert.Equal(("Insurance is due around 14 January", "Unless the payment on 27 December was for it."), (Latest.Title, Latest.Body));
        At("2027-01-12T00:00:00Z");
        Assert.Equal(0, await RoundAsync());
    }

    [Fact]
    public async Task Told_of_once_well_ahead_and_unpaid_it_is_not_said_again()
    {
        At("2026-12-24T00:00:00Z");
        await BillAsync("Insurance", Day(2027, 1, 14), 1240_00, remind: 21);
        Assert.Equal(1, await RoundAsync());
        At("2027-01-11T00:00:00Z");
        Assert.Equal(0, await RoundAsync());
    }

    [Fact]
    public async Task There_is_one_last_word_though_a_payment_turns_up_after_it()
    {
        await BillAsync("Insurance", Day(2027, 1, 14), 240_00);
        At("2027-01-11T00:00:00Z");
        Assert.Equal(1, await RoundAsync());

        // Imported a day later.
        At("2027-01-12T00:00:00Z");
        await home.SpendAsync(account, Day(2027, 1, 5), -240_00, "Insurance");
        Assert.Equal(0, await RoundAsync());
        Assert.Single(await ListedAsync());
    }

    [Fact]
    public async Task One_whose_payment_was_another_bills_is_said_to_be_due_after_all()
    {
        var item = await BillAsync("Insurance", Day(2027, 1, 14), 1240_00);
        var paid = await home.SpendAsync(account, Day(2026, 12, 24), -1240_00, "Insurance");
        Assert.Equal(1, await RoundAsync());
        Assert.Equal("Insurance: was this it, on 24 December?", Latest.Title);

        // It paid the other one, which nobody is told of.
        var other = await BillAsync("Insurance 2", Day(2027, 1, 13), 1240_00, remind: -1);
        await api.MatchOccurrenceAsync(new() { Id = other.Id, Due = other.FirstDue, TransactionId = paid.Id }, Ct);

        Assert.Equal(1, await RoundAsync());
        Assert.Equal(("Insurance is due around 14 January", $"/prospera/recurring/{item.Id}/2027-01-14"), (Latest.Title, Latest.Path));
        Assert.Single(await ListedAsync());
    }

    [Fact]
    public async Task Last_months_payment_is_not_taken_for_this_months()
    {
        await BillAsync("Rent", Day(2026, 11, 28), 1000_00, Frequency.Monthly);
        // Late for November's, and nothing else.
        await home.SpendAsync(account, Day(2026, 12, 2), -1000_00, "Rent");

        Assert.Equal(1, await RoundAsync());
        Assert.Equal("Rent is due on 28 December", Latest.Title);
    }

    [Theory]
    [InlineData("skipped")]
    [InlineData("matched")]
    public async Task What_was_taken_back_by_mistake_is_told_again(string how)
    {
        var item = await BillAsync("Insurance", Day(2027, 1, 14), 1240_00);
        Assert.Equal(1, await RoundAsync());
        var other = how == "matched" ? await home.SpendAsync(account, Day(2026, 12, 20), -30_00, "Lunch") : null;

        for (var time = 1; time <= 2; time++)
        {
            if (other is null) await api.SkipOccurrenceAsync(new() { Id = item.Id, Due = item.FirstDue }, Ct);
            else await api.MatchOccurrenceAsync(new() { Id = item.Id, Due = item.FirstDue, TransactionId = other.Id }, Ct);
            Assert.Equal(0, await RoundAsync());
            Assert.Empty(await ListedAsync());

            await api.ClearOccurrenceAsync(new() { Id = item.Id, Due = item.FirstDue }, Ct);
            Assert.Equal(1, await RoundAsync());
            Assert.Equal(("Insurance is due around 14 January", $"2027-01-14 Early {time}"), (Latest.Title, Latest.Occasion));
            Assert.Single(await ListedAsync());
            Assert.Equal(0, await RoundAsync());
        }
    }

    [Fact]
    public async Task A_weekly_one_said_four_weeks_ahead_is_one_bill()
    {
        await BillAsync("Cleaner", Day(2026, 12, 28), 90_00, Frequency.Weekly, remind: 28);

        Assert.Equal(1, await RoundAsync());
        Assert.Equal(("Cleaner is due on 28 December", "2026-12-28 Last"), (Latest.Title, Latest.Occasion));
        Assert.Equal(0, await RoundAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_fails_for_one_person_keeps_nobody_else_from_being_told(bool givesUp)
    {
        var other = ProsperaFixture.NewSubject("sam");
        using var sam = await fixture.ApiClientAsync(host, ProsperaRoles.Member, other);
        await sam.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { PersonId = home.Sam.Id });
        await KnownToFoyerAsync(sam);
        await BillAsync("ZQINSURE", Day(2027, 1, 14), 1240_00);

        Assert.Equal(1, await RoundAsync(givesUp ? Stop.GivesUpForOne : Stop.FailsForOne));
        Assert.Equal(other, Assert.Single(told).Subject);
        Assert.Contains(host.Logs.Lines, l => l.Contains(givesUp ? nameof(TaskCanceledException) : nameof(InvalidOperationException), StringComparison.Ordinal));
        NothingLogged("ZQINSURE");

        Assert.Equal(1, await RoundAsync());
        Assert.Equal(subject, told.Last().Subject);
    }

    [Fact]
    public async Task A_likely_bill_is_told_of_as_that_and_not_again_once_it_is_added()
    {
        var found = await LikelyAsync();
        Assert.Equal(1, await RoundAsync());
        // Four days off, so it's still the first of two.
        Assert.Equal(("Car Rego is likely due around 29 December", "/prospera/recurring/found", "2026-12-29 Early"), (Latest.Title, Latest.Path, Latest.Occasion));

        await api.CreateRecurringItemAsync(new()
        {
            Name = "Rego", Kind = RecurringKind.Bill, AccountId = found.AccountId, CategoryId = spending.Id, AmountCents = found.AmountCents, Frequency = found.Frequency, FirstDue = Day(2026, 12, 31), MatchText = found.MatchText,
        }, Ct);
        Assert.Equal(0, await RoundAsync());
        Assert.Single(await ListedAsync());

        At("2026-12-28T00:00:00Z");
        Assert.Equal(1, await RoundAsync());
        Assert.Equal("Rego is due around 31 December", Latest.Title);
        Assert.Equal(0, await RoundAsync());
    }

    [Fact]
    public async Task A_likely_bill_that_is_dismissed_is_taken_back()
    {
        var found = await LikelyAsync();
        Assert.Equal(1, await RoundAsync());

        await home.PostAsync<DismissRecurringSuggestionResponse>("/prospera/v1/recurring/suggestions:dismiss", new DismissRecurringSuggestionRequest { AccountId = found.AccountId, Key = found.Key });

        Assert.Equal(0, await RoundAsync());
        Assert.Empty(await ListedAsync());
    }

    [Fact, Setting("prospera.bills_at")]
    public async Task It_comes_at_the_time_they_chose_where_they_are_or_later_that_day()
    {
        await BillAsync("Insurance", Day(2027, 1, 14), 1240_00);
        // A minute to eight at home.
        At("2026-12-24T21:59:00Z");
        Assert.Equal(0, await RoundAsync());
        At("2026-12-24T22:00:00Z");
        Assert.Equal(1, await RoundAsync());

        // Two hours behind, in Perth. Nobody looked at eight there, and it comes all the same.
        (await home.Client.PatchAsJsonAsync("/v1/time-zone", new { chosen = "Australia/Perth" }, Ct)).EnsureSuccessStatusCode();
        await BillAsync("Rates", Day(2027, 1, 10), 612_00, Frequency.Quarterly);
        At("2026-12-24T23:59:00Z");
        Assert.Equal(0, await RoundAsync());
        At("2026-12-25T13:00:00Z");
        Assert.Equal(1, await RoundAsync());

        await ChooseOwnAsync("bills_at", "18:30");
        await BillAsync("Water", Day(2027, 1, 8), 800_00, Frequency.Quarterly);
        At("2026-12-26T10:29:00Z");
        Assert.Equal(0, await RoundAsync());
        At("2026-12-26T10:30:00Z");
        Assert.Equal(1, await RoundAsync());
    }

    [Fact]
    public async Task Each_hears_of_their_own_and_joint_ones_and_somebody_not_let_in_of_none()
    {
        var other = ProsperaFixture.NewSubject("sam");
        using var sam = await fixture.ApiClientAsync(host, ProsperaRoles.Member, other);
        await sam.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { PersonId = home.Sam.Id });
        await KnownToFoyerAsync(sam);
        // Neither a child nor someone who has never opened Prospera.
        using var child = await fixture.ApiClientAsync(host, ProsperaFixture.Child, ProsperaFixture.NewSubject("child"));
        await KnownToFoyerAsync(child);
        using var guest = await fixture.ApiClientAsync(host, ProsperaRoles.Member, ProsperaFixture.NewSubject("guest"));
        await KnownToFoyerAsync(guest);
        await BillAsync("Insurance", Day(2027, 1, 14), 1240_00);
        await BillAsync("Course", Day(2027, 1, 12), 900_00, from: await home.AddAsync());

        Assert.Equal(2, await RoundAsync());
        Assert.Equal([(subject, "2 bills are coming up"), (other, "Insurance is due around 14 January")], told.Select(t => (t.Subject, t.Notice.Title)).OrderBy(t => t.Subject == other));

        await LetInAsync(other, false);
        await BillAsync("Rates", Day(2027, 1, 10), 612_00, Frequency.Quarterly);
        Assert.Equal(1, await RoundAsync());
        Assert.Equal(subject, told.Last().Subject);
    }

    [Fact]
    public async Task Let_out_and_in_again_they_get_one_notice_of_what_is_still_to_come()
    {
        foreach (var (name, day) in new[] { ("Insurance", Day(2027, 1, 14)), ("Course", Day(2027, 1, 2)), ("Rates", Day(2027, 1, 20)), ("Water", Day(2027, 1, 22)) }) await BillAsync(name, day, 700_00);
        // Of the first two.
        Assert.Equal(1, await RoundAsync());
        await LetInAsync(subject, false);
        await BillAsync("Gone by", Day(2026, 12, 30), 800_00);
        At("2027-01-05T00:00:00Z");
        Assert.Equal(0, await RoundAsync());

        await LetInAsync(subject, true);

        Assert.Equal(1, await RoundAsync());
        Assert.Equal(("2 bills are coming up", "Rates around 20 January, $700.00; Water around 22 January, $700.00."), (Latest.Title, Latest.Body));
        Assert.Equal(2, told.Count);
    }

    [Fact]
    public async Task Cleared_it_takes_back_what_was_told_and_put_back_it_tells_nothing_again()
    {
        const string address = "/prospera/v1/start-again";
        await BillAsync("Insurance", Day(2027, 1, 14), 1240_00);
        Assert.Equal(1, await RoundAsync());

        var cleared = await home.PostAsync<StartAgainStatus>(address, new StartAgainRequest { RequestId = Guid.NewGuid().ToString(), Phrase = "clear everything" });
        Assert.Empty(await ListedAsync());
        Assert.False(await fixture.WithDatabaseAsync(db => db.BillReminders.AnyAsync(Ct), host));
        Assert.Equal(0, await RoundAsync());

        await home.PostAsync<StartAgainStatus>($"{address}/{cleared.LatestId}:putBack", new PutBackRequest { RequestId = Guid.NewGuid().ToString(), LatestId = cleared.LatestId });
        Assert.True(await fixture.WithDatabaseAsync(db => db.BillReminders.AnyAsync(Ct), host));
        Assert.Equal(0, await RoundAsync());
        Assert.Single(told);
    }

    /// <summary>The worker's own round: everything it needs is there, and with Prospera off it does nothing.</summary>
    [Fact]
    public async Task The_worker_has_what_it_needs_and_rests_while_Prospera_is_off()
    {
        await BillAsync("Insurance", Day(2027, 1, 14), 1240_00);
        await using (var scope = host.Services.CreateAsyncScope()) Assert.NotNull(scope.ServiceProvider.GetRequiredService<BillReminders>());
        await RunSqlAsync($"UPDATE home.parts SET is_on = false WHERE id = 'prospera'");
        host.Services.GetRequiredService<Foyer.Host.Parts.PartsStore>().Forget();

        Assert.Equal(0, await BillReminderWorker.RoundAsync(host.Services.GetRequiredService<IServiceScopeFactory>(), Ct));
        Assert.Equal(0, await RoundAsync());
    }
}
