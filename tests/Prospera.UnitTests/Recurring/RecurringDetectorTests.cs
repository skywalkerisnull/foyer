using Prospera.Forecasting;
using Prospera.Server.Recurring;

namespace Prospera.UnitTests.Recurring;

public class RecurringDetectorTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    private static Seen Row(string date, long cents, string text = "NETFLIX.COM 4471 SYDNEY") => new(Account, DateOnly.Parse(date), cents, text);

    private static Seen[] Every(int days, int times, string last, long cents, string text = "ACME PAY") =>
        [.. Enumerable.Range(0, times).Select(i => new Seen(Account, DateOnly.Parse(last).AddDays(-days * i), cents, text))];

    [Theory]
    [InlineData("NETFLIX.COM 4471 SYDNEY", "NETFLIX.COM SYDNEY")]
    [InlineData("AGL 12 0098871", "AGL 12")]
    [InlineData("REF123456ABC 7", "REFABC 7")]
    [InlineData("0098871", "")]
    public void A_key_leaves_out_long_numbers(string text, string key) => Assert.Equal(key, RecurringDetector.KeyOf(text));

    [Fact]
    public void Monthly_and_fixed()
    {
        var history = new[] { Row("2026-12-12", -8900), Row("2026-09-12", -8900), Row("2026-10-12", -8900), Row("2026-11-12", -8900) };

        var found = Assert.Single(RecurringDetector.Suggest(history, Usual.Alike));

        Assert.Equal(("NETFLIX.COM SYDNEY", Account, Frequency.Monthly, -8900L, false, new DateOnly(2027, 1, 12)),
            (found.Key, found.AccountId, found.Frequency, found.AmountCents, found.Varies, found.NextDue));
        Assert.Equal(history.OrderBy(h => h.Date), found.Evidence);
    }

    [Fact]
    public void Fortnightly_pay()
    {
        var found = Assert.Single(RecurringDetector.Suggest(Every(14, 6, "2026-12-17", 345077), Usual.Alike));

        Assert.Equal((Frequency.Fortnightly, 345077L, false, new DateOnly(2026, 12, 31)), (found.Frequency, found.AmountCents, found.Varies, found.NextDue));
    }

    [Fact]
    public void Quarterly_that_varies_goes_by_its_median()
    {
        var found = Assert.Single(RecurringDetector.Suggest([Row("2026-06-03", -48900), Row("2026-09-03", -52000), Row("2026-12-03", -54820)], Usual.Alike));

        Assert.Equal((Frequency.Quarterly, -52000L, true, new DateOnly(2027, 3, 3)), (found.Frequency, found.AmountCents, found.Varies, found.NextDue));
    }

    [Fact]
    public void Two_a_year_apart_are_enough_and_one_is_not()
    {
        var found = Assert.Single(RecurringDetector.Suggest([Row("2025-01-14", -215000), Row("2026-01-14", -215000)], Usual.Alike));

        Assert.Equal((Frequency.Yearly, -215000L, new DateOnly(2027, 1, 14)), (found.Frequency, found.AmountCents, found.NextDue));
        Assert.Empty(RecurringDetector.Suggest([Row("2026-01-14", -215000)], Usual.Alike));
        // Two of anything shorter are not.
        Assert.Empty(RecurringDetector.Suggest([Row("2026-11-14", -215000), Row("2026-12-14", -215000)], Usual.Alike));
    }

    [Theory]
    [InlineData(7, 4, Frequency.Weekly)]
    [InlineData(28, 5, Frequency.FourWeekly)]
    [InlineData(182, 3, Frequency.HalfYearly)]
    public void Other_steps(int days, int times, Frequency frequency) =>
        Assert.Equal(frequency, Assert.Single(RecurringDetector.Suggest(Every(days, times, "2026-12-17", -1000), Usual.Alike)).Frequency);

    [Theory]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(20)]
    [InlineData(60)]
    [InlineData(120)]
    public void Steps_that_are_no_period_are_nothing(int days) => Assert.Empty(RecurringDetector.Suggest(Every(days, 5, "2026-12-17", -1000), Usual.Alike));

    [Fact]
    public void The_latest_amount_is_used_while_all_are_close()
    {
        // 1000 and 1040 are within 5% of the median, 1000.
        var found = Assert.Single(RecurringDetector.Suggest([Row("2026-10-12", -1000), Row("2026-11-12", -1000), Row("2026-12-12", -1040)], Usual.Alike));

        Assert.Equal((-1040L, false), (found.AmountCents, found.Varies));
    }

    [Fact]
    public void Groceries_are_not_a_weekly_bill()
    {
        long[] amounts = [-9630, -14050, -12845, -24890, -14000, -15000, -13460, -18015];
        int[] gaps = [0, 5, 7, 9, 6, 7, 8, 7];
        var day = new DateOnly(2026, 10, 1);
        var shops = amounts.Select((cents, i) => new Seen(Account, day = day.AddDays(gaps[i]), cents, "WOOLWORTHS 1234")).ToList();

        Assert.Empty(RecurringDetector.Suggest(shops, Usual.Alike));
    }

    [Fact]
    public void Three_gaps_in_four_must_fit()
    {
        // Gaps of 30, 31 and 61.
        Assert.Empty(RecurringDetector.Suggest([Row("2026-06-12", -8900), Row("2026-07-12", -8900), Row("2026-08-12", -8900), Row("2026-10-12", -8900)], Usual.Alike));
        // One more in step: 30, 31, 61 and 31.
        Assert.Single(RecurringDetector.Suggest(
            [Row("2026-06-12", -8900), Row("2026-07-12", -8900), Row("2026-08-12", -8900), Row("2026-10-12", -8900), Row("2026-11-12", -8900)], Usual.Alike));
    }

    [Fact]
    public void Money_both_ways_is_nothing() =>
        Assert.Empty(RecurringDetector.Suggest([.. Every(14, 6, "2026-12-17", -5000), Row("2026-12-18", 5000, "ACME PAY")], Usual.Alike));

    [Fact]
    public void Accounts_and_texts_are_looked_at_apart()
    {
        var elsewhere = Every(14, 6, "2026-12-17", -5000).Select(s => s with { AccountId = Other });

        Assert.Equal(3, RecurringDetector.Suggest([.. Every(14, 6, "2026-12-17", -5000), .. elsewhere, .. Every(7, 6, "2026-12-17", -100, "GYM")], Usual.Alike).Count);
    }

    /// <summary>The text must be found in each of the transactions, or an item made from the suggestion would never match them.</summary>
    [Fact]
    public void The_text_is_one_that_all_the_evidence_contains()
    {
        var found = Assert.Single(RecurringDetector.Suggest(
            [Row("2026-10-12", -1000, "AGL SALES 0012345 MELBOURNE"), Row("2026-11-12", -1000, "AGL SALES 0067890 MELBOURNE"), Row("2026-12-12", -1000, "AGL SALES 0011111 MELBOURNE")], Usual.Alike));

        Assert.Equal(("AGL SALES MELBOURNE", "AGL SALES"), (found.Key, found.Text));
        Assert.Equal("ACME PAY", Assert.Single(RecurringDetector.Suggest(Every(14, 6, "2026-12-17", 5000), Usual.Alike)).Text);
        // The same number every time belongs to it.
        Assert.Equal("NETFLIX.COM 4471 SYDNEY", Assert.Single(RecurringDetector.Suggest(Every(14, 6, "2026-12-17", -5000, "NETFLIX.COM 4471 SYDNEY"), Usual.Alike)).Text);
        Assert.Empty(RecurringDetector.Suggest(Every(14, 6, "2026-12-17", -5000, "0012345"), Usual.Alike));
    }

    [Fact]
    public void Very_large_amounts_fit() =>
        Assert.Equal(-10_000_000_000_000, Assert.Single(RecurringDetector.Suggest(Every(7, 4, "2026-12-17", -10_000_000_000_000), Usual.Alike)).AmountCents);

    [Fact]
    public void Transfers_go_by_the_pair_of_accounts()
    {
        string[] texts = ["TRANSFER TO JOINT", "TRANSFER TO JOINT ACCOUNT", "TRANSFER TO JOINT"];
        var rows = texts.Select((text, i) => (Other, new Seen(Account, new DateOnly(2026, 11, 19).AddDays(14 * i), -230000, text))).ToList();

        var found = Assert.Single(RecurringDetector.SuggestTransfers(rows, Usual.Alike));

        Assert.Equal((Account, Other, "TRANSFER TO JOINT", Frequency.Fortnightly, -230000L, new DateOnly(2026, 12, 31)),
            (found.AccountId, found.OtherAccountId, found.Text, found.Frequency, found.AmountCents, found.NextDue));
        Assert.Contains(Other.ToString(), found.Key, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_the_same_on_one_day_are_suggested_as_one_of_them()
    {
        var one = Every(14, 5, "2026-12-12", -4500, "PINGLE MOBILE");

        var found = Assert.Single(RecurringDetector.Suggest([.. one, .. one], Usual.Alike));

        Assert.Equal((Frequency.Fortnightly, -4500L, 2, 5), (found.Frequency, found.AmountCents, found.SameDay, found.Evidence.Count));
    }

    [Fact]
    public void Extra_transfers_do_not_hide_a_steady_one()
    {
        var steady = Every(14, 6, "2026-12-17", -230000, "TRANSFER TO JOINT 4821");
        string[] days = ["2026-10-20", "2026-11-01", "2026-12-08"];
        var rows = steady.Concat(days.Select(d => new Seen(Account, DateOnly.Parse(d), -150000, "EXTRA TO JOINT 4821"))).Select(s => (Other, s)).ToList();

        var found = Assert.Single(RecurringDetector.SuggestTransfers(rows, Usual.Alike));

        Assert.Equal((Frequency.Fortnightly, -230000L, "TRANSFER TO JOINT 4821", $"TRANSFER {Other} TRANSFER TO JOINT"), (found.Frequency, found.AmountCents, found.Text, found.Key));
    }

    private static Seen[] Bills(string[] texts, params long[] amounts) => [.. texts.Select((text, i) => Row($"2026-{10 + i}-12", amounts[i % amounts.Length], text))];

    [Fact]
    public void The_text_is_never_only_the_banks_words()
    {
        string[] texts = ["DIRECT DEBIT 100200 AGL SALES", "DIRECT DEBIT 100311 AGL SALES", "DIRECT DEBIT 100422 AGL SALES"];

        var found = Assert.Single(RecurringDetector.Suggest(Bills(texts, -24000, -20000, -26000), Usual.Alike));

        Assert.Equal(("AGL SALES", true), (found.Text, found.Varies));
    }

    [Fact]
    public void The_text_is_one_that_no_other_transaction_of_the_account_has()
    {
        string[] texts = ["CITY COUNCIL 100200 RATES", "CITY COUNCIL 100311 RATES", "CITY COUNCIL 100422 RATES"];
        var bills = Bills(texts, -24000, -20000, -26000);

        // The longer words are on the parking as well.
        Assert.Equal("RATES", Assert.Single(RecurringDetector.Suggest(bills, Usual.Alike, [.. bills, Row("2026-12-20", -1500, "CITY COUNCIL PARKING")])).Text);
        // Money in never pays a bill, and another account's transactions don't either.
        Assert.Equal("CITY COUNCIL", Assert.Single(RecurringDetector.Suggest(bills,
            Usual.Alike, [.. bills, Row("2026-12-20", 1500, "CITY COUNCIL REFUND"), Row("2026-12-20", -1500, "CITY COUNCIL PARKING") with { AccountId = Other }])).Text);
    }

    [Theory]
    [InlineData("DIRECT DEBIT")]
    [InlineData("EFTPOS")]
    [InlineData("PAYMENT TO")]
    [InlineData("DIRECT CREDIT")]
    [InlineData("CARD PURCHASE")]
    public void Without_a_text_of_its_own_only_a_fixed_amount_is_suggested(string words)
    {
        string[] texts = [$"{words} 100200", $"{words} 100311", $"{words} 100422"];

        Assert.Empty(RecurringDetector.Suggest(Bills(texts, -24000, -20000, -26000), Usual.Alike));
        var bills = Bills(texts, -24000);
        var gym = Row("2026-12-20", -1500, $"{words} 777123 CITY GYM");
        Assert.Equal((words, false), Assert.Single(RecurringDetector.Suggest(bills, Usual.Alike, [.. bills, gym])) is var fixedOne ? (fixedOne.Text, fixedOne.Varies) : default);
        // Neither the text nor the amount tells it from this one.
        Assert.Empty(RecurringDetector.Suggest(bills, Usual.Alike, [.. bills, gym with { AmountCents = -24100 }]));
    }

    [Fact]
    public void A_transfer_is_told_from_those_to_other_accounts()
    {
        var steady = Bills(["TRANSFER TO XX1", "TRANSFER TO XX1", "TRANSFER TO XX1"], -24000, -20000, -26000);
        var transfers = steady.Select(s => (Other, s)).ToList();
        var elsewhere = Row("2026-12-01", -5000, "TRANSFER TO XX1");

        Assert.Single(RecurringDetector.SuggestTransfers(transfers, Usual.Alike, steady));
        Assert.Empty(RecurringDetector.SuggestTransfers(transfers, Usual.Alike, [.. steady, elsewhere]));
    }
}
