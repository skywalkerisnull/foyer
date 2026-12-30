using Prospera.Contracts.V1;
using Prospera.Server.Feeds;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Feeds;

/// <summary>
/// What the database's own tests of bank feeds go through (<c>BankFeedTests</c>), by the same rules but in memory: the invented company is asked as a round asks it, its ids are made with a key, and nobody
/// says which way round it writes unless it is asked. It is 20 December 2026 to begin with.
/// </summary>
public sealed class FeedStoriesTests
{
    private const string Account = "acc-1";

    private readonly StandInProvider first = new(), second = new("other", "Other company");
    private readonly InventedLedger ledger = new(1_000_00) { AmountsTurned = null, BalanceTurned = null };
    private FeedPrints prints = new(1, new byte[32]);
    private DateOnly today = new(2026, 12, 20);

    public FeedStoriesTests() => first.Accounts[Account] = ("Everyday Example", "00114321", 1_000_00);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly December(int day) => new(2026, 12, day);

    /// <summary>A payment at the bank. The balance there follows it.</summary>
    private void Bank(int number, int day, long cents, string words)
    {
        if (!first.Settled.TryGetValue(Account, out var its)) first.Settled[Account] = its = [];
        its.Add(new($"p-{number}", December(day), Math.Abs(cents), cents > 0, words));
        var (name, digits, balance) = first.Accounts[Account];
        first.Accounts[Account] = (name, digits, balance + cents);
    }

    private static (IEnumerable<int>, IEnumerable<int>) AsTicked(IReadOnlyList<PlannedRow> rows) => ([], []);

    private Task<TakenIn> ConfirmedAsync(StandInProvider? from = null) => FetchedAsync(AsTicked, from);

    private async Task<TakenIn> FetchedAsync(Func<IReadOnlyList<PlannedRow>, (IEnumerable<int>, IEnumerable<int>)>? person = null, StandInProvider? from = null, bool isWithBalance = true)
    {
        var provider = from ?? first;
        if (!provider.Settled.ContainsKey(Account)) provider.Settled[Account] = [];
        var access = new FeedAccess(new Dictionary<string, string> { ["customer"] = "7", ["token"] = StandInProvider.Token }, new CountedPace());
        var account = new FeedAccountRef(provider.Consent, Account);
        var read = await provider.ReadAsync(access, account, ledger.From(today), today, Ct);
        var balances = await provider.BalancesAsync(access, [account], Ct);
        return ledger.Fetch(prints.Of(read), today, isWithBalance ? balances.GetValueOrDefault(account) : null, person, prints.Provider(provider.Info.Id));
    }

    private void File(params (int Day, long Cents, string Words)[] rows) =>
        ledger.File(new([.. rows.Select((r, i) => new ParsedRow(i + 1, December(r.Day), r.Cents, r.Words, null))], [], null, null), _ => []);

    private IEnumerable<long> Amounts => ledger.All.OrderByDescending(k => k.Date).Select(k => k.Cents);

    [Fact]
    public async Task The_first_is_looked_through_without_a_question_about_signs_and_the_next_goes_in_by_itself()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        Assert.Equal([FeedDoubt.First], (await FetchedAsync()).Plan!.Doubts);
        await ConfirmedAsync();
        today = today.AddDays(1);
        Bank(3, 20, -30_00, "Hardware");
        Assert.False((await FetchedAsync()).Waits);
        Assert.Equal([-30_00, -9_50, -45_00], Amounts);
        Assert.Empty((await FetchedAsync()).Saved);
    }

    [Fact]
    public async Task The_same_from_a_feed_and_then_a_file_are_here_once()
    {
        Bank(1, 13, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe"); Bank(3, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        File((12, -45_00, "Grocer 12 card purchase"), (14, -9_50, "Cafe"), (14, -9_50, "Cafe"));
        Assert.Equal(3, ledger.All.Count);
    }

    [Fact]
    public async Task Other_ids_and_other_days_save_nothing_twice()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe"); Bank(3, 15, -7_25, "Bakery");
        await ConfirmedAsync();
        today = today.AddDays(1);
        first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = p.Id + "-again", Date = p.Date.AddDays(1) })];
        await FetchedAsync();
        Assert.Equal(3, ledger.All.Count);
    }

    [Fact]
    public async Task What_the_bank_no_longer_shows_stays()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        first.Settled[Account].RemoveAt(1);
        Assert.False((await FetchedAsync()).Waits);
        Assert.Equal([today, null], ledger.All.OrderByDescending(k => k.Date).Select(k => k.GoneOn));
    }

    [Fact]
    public async Task After_forty_days_paused_nothing_in_between_is_passed_over()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        await ConfirmedAsync();
        var covered = ledger.CoveredTo;
        first.Settled[Account].Add(new("p-2", December(22), 11_00, false, "Bus"));
        first.Settled[Account].Add(new("p-3", new(2027, 1, 25), 12_00, false, "Hardware"));
        today = today.AddDays(40);
        if ((await FetchedAsync()).Waits) await ConfirmedAsync();
        Assert.Equal([-12_00, -11_00, -45_00], Amounts);
        Assert.Equal(covered, ledger.CoveredTo);
        today = today.AddDays(1);
        await FetchedAsync();
        Assert.Equal(new DateOnly(2027, 1, 29), ledger.CoveredTo);
    }

    /// <summary>The company answers with all it has, which ends some days ago, and with a balance of today.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(40)]
    public async Task One_that_is_days_behind_passes_nothing_over_when_it_catches_up(int days)
    {
        Bank(1, 12, -45_00, "Grocer 12");
        await ConfirmedAsync();
        var covered = ledger.CoveredTo;
        today = today.AddDays(days);
        var missed = new StandInPayment("p-2", today.AddDays(1 - days), 11_00, false, "Bus");
        first.FreshAt = new(today.ToDateTime(new(5, 0)), TimeSpan.Zero);
        await FetchedAsync();
        if (days > FeedDays.LookBack) Assert.Equal(covered, ledger.CoveredTo);

        today = today.AddDays(1);
        first.FreshAt = new(today.ToDateTime(new(5, 0)), TimeSpan.Zero);
        first.Settled[Account].Add(missed);
        if ((await FetchedAsync()).Waits) await ConfirmedAsync();
        Assert.Equal([-11_00, -45_00], Amounts);
        Assert.Equal(today.AddDays(-1), ledger.CoveredTo);
    }

    /// <summary>After a long stop the company still lacks more than the three weeks that a fetch looks back on, on the second day too, and for some days more.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task One_that_is_weeks_behind_after_a_long_stop_passes_nothing_over(bool givesBalance, bool hasNewIds)
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        today = today.AddDays(60);
        var late = new StandInPayment("p-3", today.AddDays(-28), 11_00, false, "Bus");
        if (givesBalance) first.Accounts[Account] = ("Everyday Example", "00114321", first.Accounts[Account].BalanceCents - 11_00);
        for (var i = 0; i < 10; i++)
        {
            await FetchedAsync(isWithBalance: givesBalance);
            // It moves on all the same, by another payment each day.
            first.Settled[Account].Add(new($"d-{i}", today, 1_00, false, $"Kiosk {i}"));
            if (givesBalance) first.Accounts[Account] = ("Everyday Example", "00114321", first.Accounts[Account].BalanceCents - 1_00);
            today = today.AddDays(1);
        }

        Assert.True(late.Date < ledger.CoveredTo!.Value.AddDays(-FeedDays.LookBack));
        first.Settled[Account].Add(late);
        if (hasNewIds) first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = "new-" + p.Id })];
        var shown = await FetchedAsync(isWithBalance: givesBalance);
        // So late a one is never saved without a word.
        Assert.Equal(["Kiosk 9", "Bus"], shown.Rows.Where(r => r.State == RowState.New).Select(r => r.Row.Description).Order().Reverse());
        Assert.Contains(FeedDoubt.Old, shown.Plan!.Doubts);
        await FetchedAsync(AsTicked, isWithBalance: givesBalance);
        Assert.Equal(13, ledger.All.Count);
        Assert.Single(ledger.All, k => k.Cents == -11_00);
        Assert.Single(ledger.All, k => k.Cents == -45_00);
    }

    /// <summary>One that is weeks behind all the time, though its balance is fresh. No stop shows that; the balance does.</summary>
    [Fact]
    public async Task While_the_balance_differs_a_fetch_begins_before_the_day_it_last_agreed()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        await ConfirmedAsync();
        today = today.AddDays(1);
        await FetchedAsync();
        var agreed = ledger.AgreedTo;
        Assert.NotNull(agreed);
        first.Accounts[Account] = ("Everyday Example", "00114321", first.Accounts[Account].BalanceCents - 11_00);
        var late = new StandInPayment("p-2", today.AddDays(1), 11_00, false, "Bus");
        for (var i = 0; i < 35; i++)
        {
            today = today.AddDays(1);
            first.FreshAt = new(today.ToDateTime(new(5, 0)), TimeSpan.Zero);
            await FetchedAsync();
        }

        Assert.Equal((agreed, agreed.Value.AddDays(-FeedDays.LookBack)), (ledger.AgreedTo, ledger.From(today)));
        first.Settled[Account].Add(late);
        await FetchedAsync();
        await ConfirmedAsync();
        Assert.Equal([-11_00, -45_00], Amounts);
        Assert.False(ledger.IsOff);
        Assert.Equal(ledger.CoveredTo!.Value.AddDays(-FeedDays.LookBack), ledger.From(today));
    }

    [Fact]
    public async Task One_empty_answer_neither_drops_what_waits_nor_covers_the_days()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        var covered = ledger.CoveredTo;
        Bank(3, 11, -7_00, "Butcher");
        today = today.AddDays(1);
        Assert.Equal([FeedDoubt.Old], (await FetchedAsync()).Plan!.Doubts);

        first.Settled[Account].Clear();
        today = today.AddDays(1);
        Assert.Null((await FetchedAsync()).Plan);
        Assert.Null((await FetchedAsync()).Plan);
        Assert.Equal(covered, ledger.CoveredTo);
        today = today.AddDays(1);
        Assert.Equal([FeedDoubt.NotWhole], (await FetchedAsync()).Plan!.Doubts);
        Assert.Equal((2, covered), (ledger.All.Count(k => k.GoneOn == today), ledger.CoveredTo));
    }

    [Fact]
    public async Task Another_company_carries_on_with_nothing_twice_or_missed()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        today = today.AddDays(3);
        second.Accounts[Account] = ("Example everyday", "00114321", 1_000_00);
        second.Settled[Account] = [new("z-1", December(12), 45_00, false, "GROCER 12 CARD"), new("z-2", December(14), 9_50, false, "CAFE"), new("z-3", December(21), 5_00, false, "Bus")];
        (ledger.IsFirst, ledger.Begins, ledger.CoveredTo) = (true, null, null);
        await ConfirmedAsync(second);
        Assert.Equal([-5_00, -9_50, -45_00], Amounts);
        today = today.AddDays(1);
        second.Settled[Account].Add(new("z-4", December(23), 6_00, false, "Kiosk"));
        Assert.False((await FetchedAsync(from: second)).Waits);
        Assert.Equal(4, ledger.All.Count);
    }

    [Fact]
    public async Task With_the_keys_lost_what_is_here_is_known_by_what_it_says_and_nothing_is_fetched_twice()
    {
        Bank(1, 12, -45_00, "Grocer 12"); Bank(2, 14, -9_50, "Cafe"); Bank(3, 15, -7_25, "Bakery");
        await ConfirmedAsync();
        ledger.Delete(ledger.All.Single(k => k.Cents == -7_25));
        prints = new(2, [.. Enumerable.Repeat((byte)1, 32)]);
        // Its accounts are listed anew, so it is matched again and the first fetch is shown.
        (ledger.IsFirst, ledger.Begins, ledger.CoveredTo) = (true, null, null);
        var shown = await FetchedAsync();
        Assert.Equal((0, true), (shown.Rows.Count(r => r.State == RowState.New), shown.Plan!.Doubts.Contains(FeedDoubt.LeftOut)));
        await ConfirmedAsync();
        today = today.AddDays(1);
        Assert.False((await FetchedAsync()).Waits);
        Assert.Equal([-9_50, -45_00], Amounts);
    }

    [Fact]
    public async Task A_deleted_one_stays_away_by_the_banks_words_and_day_whatever_it_was_called_here()
    {
        ledger.Add(December(13), -9_50, "By hand");
        Bank(2, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        ledger.Delete(Assert.Single(ledger.All));
        first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = "new-" + p.Id })];
        var waits = await FetchedAsync();
        Assert.True(waits.Plan!.Doubts.Contains(FeedDoubt.LeftOut) && Assert.Single(waits.Rows).WasLeftOut);
        await ConfirmedAsync();
        Assert.Empty(ledger.All);
    }

    [Fact]
    public async Task One_that_had_two_ids_is_left_out_once_and_comes_back_with_one_tap()
    {
        Bank(2, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = "new-" + p.Id })];
        await FetchedAsync();
        var kept = Assert.Single(ledger.All);
        Assert.Equal(2, kept.FeedIds.Count);
        foreach (var id in kept.FeedIds.ToList())
        {
            ledger.Delete(Assert.Single(ledger.All));
            Assert.Single(ledger.LeftOut.Select(l => l.Payment).Distinct());
            Assert.False((await FetchedAsync()).Waits);
            ledger.BringBack(id);
            Assert.Equal(RowState.New, Assert.Single((await FetchedAsync()).Rows).State);
            await ConfirmedAsync();
            // The other id again, for the second time round.
            first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = "p-2" })];
            await FetchedAsync();
        }
    }

    [Fact]
    public async Task One_typed_in_that_had_two_ids_stays_away_by_the_banks_words_and_comes_back_with_one_tap()
    {
        ledger.Add(December(13), -9_50, "By hand");
        Bank(2, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        Rename("second-");
        // Somebody said already that these words on that day are the payment here, so it isn't asked again, whatever the id.
        Assert.False((await FetchedAsync()).Waits);
        var kept = Assert.Single(ledger.All);
        Assert.Equal(2, kept.FeedIds.Count);
        ledger.Delete(kept);
        Rename("third-");
        Assert.True((await FetchedAsync()).Waits);
        await ConfirmedAsync();
        Assert.Empty(ledger.All);
        Assert.Single(ledger.LeftOut.Select(l => l.Payment).Distinct());
        ledger.BringBack(ledger.LeftOut[0].FeedId);
        Assert.Empty(ledger.LeftOut);
        Assert.True((await FetchedAsync()).Waits);
        await ConfirmedAsync();
        Assert.Equal("Cafe", Assert.Single(ledger.All).Words);

        void Rename(string before) => first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = before + p.Id })];
    }

    [Fact]
    public async Task One_from_long_before_waits_and_is_saved_when_somebody_says_so()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        await ConfirmedAsync();
        Bank(2, 1, -5_00, "Bus");
        today = today.AddDays(1);
        Assert.Equal([FeedDoubt.Old], (await FetchedAsync()).Plan!.Doubts);
        await ConfirmedAsync();
        Assert.Equal([-45_00, -5_00], Amounts);
    }

    [Fact]
    public async Task After_a_wrong_the_same_is_undone_the_payment_is_fetched_again()
    {
        File((18, -9_50, "Cafe one"));
        Bank(1, 16, -9_50, "Cafe two");
        await ConfirmedAsync();
        Assert.Single(ledger.Said);
        // Its fetch is taken out, and what was said goes with it.
        ledger.Said.Clear();
        (ledger.IsFirst, ledger.Begins, ledger.CoveredTo) = (true, December(16), null);
        today = today.AddDays(32);
        Assert.Contains((await FetchedAsync()).Rows, r => r.Row.Description == "Cafe two");
    }

    [Fact]
    public async Task A_payment_typed_in_since_leaves_no_gap_when_another_company_carries_on()
    {
        Bank(1, 12, -45_00, "Grocer 12");
        await ConfirmedAsync();
        today = today.AddDays(60);
        ledger.Add(new(2027, 2, 15), -3_00, "By hand");
        second.Accounts[Account] = ("Example everyday", "00114321", 1_000_00);
        second.Settled[Account] = [new("z-1", December(12), 45_00, false, "Grocer 12"), new("z-2", new(2027, 1, 5), 9_50, false, "Cafe")];
        (ledger.IsFirst, ledger.Begins, ledger.CoveredTo) = (true, null, null);
        Assert.Contains((await FetchedAsync(from: second)).Rows, r => r.Row.Description == "Cafe");
    }

    /// <summary>A deleted payment answers for one row and no more, however many ids it had.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_deleted_with_two_ids_keeps_away_itself_and_not_an_equal_one(bool isIdStillThere)
    {
        Bank(2, 14, -9_50, "Cafe");
        await ConfirmedAsync();
        first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = "new-" + p.Id })];
        await FetchedAsync();
        ledger.Delete(Assert.Single(ledger.All));
        if (!isIdStillThere) first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = "third-" + p.Id })];
        Bank(9, 14, -9_50, "Cafe");
        await FetchedAsync();
        await ConfirmedAsync();
        Assert.Equal(-9_50, Assert.Single(ledger.All).Cents);
    }

    /// <summary>The same words on the same day are never asked about twice. Another company can write them in another way.</summary>
    [Fact]
    public async Task What_was_taken_for_the_same_and_let_in_under_another_id_cant_be_put_in_twice()
    {
        File((14, -9_50, "Cafe one"));
        Bank(1, 16, -9_50, "Cafe two");
        await ConfirmedAsync();
        Assert.Single(ledger.Said);
        first.Settled[Account] = [.. first.Settled[Account].Select(p => p with { Id = "new-" + p.Id })];
        Assert.False((await FetchedAsync()).Waits);
        Assert.Single(ledger.All);

        second.Accounts[Account] = ("Example everyday", "00114321", 1_000_00);
        second.Settled[Account] = [new("z-1", December(16), 9_50, false, "CAFE TWO CARD")];
        await FetchedAsync(rows => (rows.Where(r => r.State == RowState.PossibleDuplicate).Select(r => r.Row.Line), []), second);
        Assert.Equal((2, 0), (ledger.All.Count, ledger.Said.Count));
    }

    [Fact]
    public async Task What_somebody_took_for_the_same_can_be_put_in_after_all()
    {
        File((14, -9_50, "Cafe one"));
        Bank(1, 16, -9_50, "Cafe two");
        var waits = await FetchedAsync();
        Assert.Equal(1, waits.Similar);
        await ConfirmedAsync();
        ledger.Separate(Assert.Single(ledger.Said).Key);
        Assert.False((await FetchedAsync()).Waits);
        Assert.Equal(["Cafe two", "Cafe one"], ledger.All.OrderByDescending(k => k.Date).Select(k => k.Words));
    }
}
