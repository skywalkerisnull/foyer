using Prospera.Server;
using Prospera.Server.Accounts;

namespace Prospera.UnitTests.Accounts;

public class AccountRecordsTests
{
    private static readonly DateOnly Opened = new(2025, 1, 1);
    private static readonly RecordDays Usual = RecordDays.Of(new(new Chosen()));
    private static readonly DateOnly Latest = new(2026, 9, 1);

    /// <summary>What is known some days after the latest transaction, with others so many days before it.</summary>
    private static AccountRecords After(int days, params int[] before) =>
        AccountRecords.Of(Opened, [Latest, .. before.Select(b => Latest.AddDays(-b))], Latest.AddDays(days), Usual);

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    public void An_everyday_account_is_old_after_a_week(int days, bool old)
    {
        // Its longest gap is 3 days, so the week decides.
        var records = After(days, 1, 4, 5, 7);

        Assert.Equal((Latest, days, 3, old), (records.Latest, records.DaysAgo, records.UsualDays, records.IsOld));
    }

    [Theory]
    [InlineData(31, false)]
    [InlineData(32, true)]
    public void A_monthly_savings_account_is_old_after_its_longest_month(int days, bool old)
    {
        // 1 September, 1 August, 1 July and 2 June: 31, 31 and 29 days.
        var records = After(days, 31, 62, 91);

        Assert.Equal((31, old), (records.UsualDays, records.IsOld));
    }

    /// <summary>
    /// A card used on 6 and 8 October and on 3 November, and never since: 28 days in two gaps, and (28 / 80)^2 = 12 in a hundred go 52 days more. A busy one is missing some as soon as it is old, one that
    /// is used each week or month like clockwork too, though four months are 92 days and not 91, and one of four gaps in 8 days after 17: (8 / 25)^4 = 1 in a hundred.
    /// </summary>
    [Theory]
    [InlineData(52, false, 26, 28)]
    [InlineData(61, true, 26, 28)]
    [InlineData(8, true, 1, 4, 5, 7, 9, 10, 12, 15, 16, 20)]
    [InlineData(8, true, 7, 14, 21, 28)]
    [InlineData(32, true, 31, 62, 91)]
    [InlineData(32, true, 31, 61, 92)]
    [InlineData(32, false, 31, 61)]
    [InlineData(32, false, 5, 31, 61, 92)]
    [InlineData(36, false, 60, 120, 180)]
    [InlineData(17, true, 2, 4, 6, 8)]
    [InlineData(36, false, 10)]
    public void A_card_used_now_and_then_is_old_and_nobody_knows_that_it_misses_some(int days, bool misses, params int[] before)
    {
        var records = After(days, before);

        Assert.Equal((true, misses), (records.IsOld, records.IsMissingSome));
    }

    [Theory]
    [InlineData(35, false)]
    [InlineData(36, true)]
    public void A_dormant_account_has_35_days(int days, bool old)
    {
        // Two days in the 13 weeks, however many came before.
        var records = After(days, 10, 92, 93, 94);

        Assert.Equal((35, old), (records.UsualDays, records.IsOld));
        Assert.Equal(old, After(days).IsOld);
    }

    [Theory]
    [InlineData(35, false)]
    [InlineData(36, true)]
    public void An_account_just_opened_counts_from_its_opening(int days, bool old)
    {
        var records = AccountRecords.Of(Opened, [], Opened.AddDays(days), Usual);

        Assert.Equal((null, days, 35, old), (records.Latest, records.DaysAgo, records.UsualDays, records.IsOld));
    }

    [Fact]
    public void Several_on_a_day_are_one_day_and_later_ones_do_not_count()
    {
        var records = AccountRecords.Of(Opened, [Latest, Latest, Latest.AddDays(-2), Latest.AddDays(20)], Latest.AddDays(10), Usual);

        Assert.Equal((Latest, 10, 35, false), (records.Latest, records.DaysAgo, records.UsualDays, records.IsOld));
    }

    /// <summary>A gap that began before the 13 weeks isn't in them.</summary>
    [Fact]
    public void Only_gaps_inside_the_13_weeks_count() => Assert.Equal(6, After(8, 6, 12, 92).UsualDays);

    [Fact, Setting("prospera.records_quiet")]
    public void A_busy_account_may_be_quiet_for_as_long_as_the_home_says() =>
        Assert.Equal((true, false), (With(ProsperaSettings.RecordsQuiet, 4, 5, 1, 2, 3).IsOld, With(ProsperaSettings.RecordsQuiet, 14, 14, 1, 2, 3).IsOld));

    [Fact, Setting("prospera.records_look_back")]
    public void Gaps_count_as_far_back_as_the_home_says() => Assert.Equal(80, With(ProsperaSettings.RecordsLookBack, 182, 8, 6, 12, 92).UsualDays);

    [Fact, Setting("prospera.records_fewest")]
    public void Two_days_are_enough_where_the_home_says_so() => Assert.Equal(10, With(ProsperaSettings.RecordsFewest, 2, 8, 10).UsualDays);

    [Fact, Setting("prospera.records_unknown")]
    public void An_account_with_hardly_any_may_be_quiet_for_as_long_as_the_home_says() => Assert.Equal(60, With(ProsperaSettings.RecordsUnknown, 60, 8).UsualDays);

    private static AccountRecords With(Foyer.Setting<int> setting, int value, int days, params int[] before) =>
        AccountRecords.Of(Opened, [Latest, .. before.Select(b => Latest.AddDays(-b))], Latest.AddDays(days), RecordDays.Of(new(new Chosen().With(setting, value))));
}
