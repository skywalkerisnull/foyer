using Prospera.Server.Accounts;
using Prospera.Server.NetWorth;

namespace Prospera.UnitTests;

public class NetWorthCalculatorTests
{
    private static readonly DateTimeOffset Start = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Share Alex = new(Guid.NewGuid(), 3333, Start);
    private static readonly Share Sam = new(Guid.NewGuid(), 3333, Start.AddDays(1));
    private static readonly Share Kim = new(Guid.NewGuid(), 3334, Start.AddDays(2));

    private static AccountSeries Series(string from, string? to, Share[] shares, params (string Date, long Cents)[] steps) =>
        new(Guid.NewGuid(), Day(from), to is null ? null : Day(to), shares, [.. steps.Select(s => new BalanceStep(Day(s.Date), s.Cents))]);

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void People_add_up_to_the_household_at_every_date()
    {
        var dates = NetWorthCalculator.Dates(Day("2024-01-31"), Day("2025-12-25"));
        AccountSeries[] accounts =
        [
            Series("2024-01-10", null, [Alex, Sam, Kim], ("2024-01-10", 100_01), ("2024-05-31", -77_77), ("2025-02-28", 1)),
            Series("2024-03-10", null, [Alex with { BasisPoints = 5000 }, Sam with { BasisPoints = 5000 }], ("2024-03-10", -500_000_01), ("2024-09-30", -499_999_99)),
            Series("2024-06-01", "2025-06-15", [Kim with { BasisPoints = 10000 }], ("2024-06-01", 3)),
        ];

        var points = NetWorthCalculator.History(accounts, dates);

        Assert.Equal(dates, points.Select(p => p.Date));
        Assert.All(points, p => Assert.Equal(p.HouseholdCents, p.ByPerson.Values.Sum()));
        Assert.Equal(1 - 499_999_99, points[^1].HouseholdCents);
    }

    [Fact]
    public void An_account_is_absent_before_it_opens_and_after_it_closes()
    {
        var account = Series("2026-02-10", "2026-04-30", [Alex with { BasisPoints = 10000 }], ("2026-02-10", 100), ("2026-03-31", 300));

        var points = NetWorthCalculator.History([account], NetWorthCalculator.Dates(Day("2026-01-31"), Day("2026-05-20")));

        Assert.Equal([0, 100, 300, 300, 0], points.Select(p => p.HouseholdCents));
    }

    [Fact]
    public void Dates_are_month_ends_and_today()
    {
        Assert.Equal(["2024-01-31", "2024-02-29", "2024-03-31", "2024-04-02"], Text(NetWorthCalculator.Dates(Day("2024-01-15"), Day("2024-04-02"))));
        Assert.Equal(["2023-02-28", "2023-03-31"], Text(NetWorthCalculator.Dates(Day("2023-02-28"), Day("2023-03-31"))));
        Assert.Equal(["2024-02-29"], Text(NetWorthCalculator.Dates(Day("2024-02-29"), Day("2024-02-29"))));
        Assert.Equal(["2024-02-10"], Text(NetWorthCalculator.Dates(Day("2024-02-01"), Day("2024-02-10"))));

        static IEnumerable<string> Text(IEnumerable<DateOnly> dates) => dates.Select(d => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Accounts_are_marked_at_the_first_point_they_count_in()
    {
        Share[] alex = [Alex with { BasisPoints = 10000 }];
        var old = Series("2025-06-01", null, alex, ("2025-06-01", 1));
        var first = Series("2026-01-02", null, alex, ("2026-01-02", 1));
        var later = Series("2026-03-01", null, alex, ("2026-03-01", 1));
        var gone = Series("2026-02-02", "2026-02-03", alex, ("2026-02-02", 1));

        var points = NetWorthCalculator.History([old, first, later, gone], NetWorthCalculator.Dates(Day("2026-01-31"), Day("2026-03-05")));

        Assert.Equal([[first.AccountId], [], [later.AccountId]], points.Select(p => p.AccountsAdded.ToArray()));
    }
}
