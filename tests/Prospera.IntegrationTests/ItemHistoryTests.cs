using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>A recurring item that was entered at a new amount stands for what was paid at the old one, so the averages don't count that besides it.</summary>
public class ItemHistoryTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    /// <summary>A Monday, so the 13 weeks are from 28 September to the day before.</summary>
    private static readonly DateOnly Today = new(2026, 12, 28);

    [Fact]
    public async Task A_bill_and_a_pay_that_rose_are_not_counted_twice()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var request = home.NewAccount(opening: 90_000_00);
        request.Source = BalanceSource.Transactions;
        var everyday = await home.AddAsync(request);
        for (var day = Today.AddDays(-7 * 51); day < Today; day = day.AddDays(7)) await home.SpendAsync(everyday, Day(day.Year, day.Month, day.Day), -60_00, "Any Market");
        for (var month = 1; month <= 12; month++) await home.SpendAsync(everyday, Day(2026, month, 5), month < 7 ? -1_750_00 : -1_900_00, "Any Insurer");
        for (var day = new DateOnly(2026, 1, 9); day < Today; day = day.AddDays(14)) await home.SpendAsync(everyday, Day(day.Year, day.Month, day.Day), 2_000_00, "Any Employer");
        await home.SpendAsync(everyday, Day(2026, 12, 27), -1);
        await ItemAsync("Any Insurer", RecurringKind.Bill, -2_100_00, Frequency.Monthly, Day(2027, 1, 5));
        await ItemAsync("Any Employer", RecurringKind.Income, 2_240_00, Frequency.Fortnightly, Day(2027, 1, 8));

        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

        // Food at 60 a week, and a cent that is rounded up. With the three payments of 1,900 besides the bill it was 5,700 / 13 more: 498.47.
        Assert.Equal(60_01, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory).WeeklyCents);
        Assert.DoesNotContain(run.Gaps, g => g.Kind is ForecastGapKind.OtherIncomeFromHistory or ForecastGapKind.IncomeFromHistory or ForecastGapKind.OneOffSpendingLeftOut);
        // Both say what they come to now, and the forecast goes on with what the items say.
        var changed = run.Gaps.Where(g => g.Kind == ForecastGapKind.ItemAmountChanged).ToDictionary(g => g.Name);
        Assert.Equal("The last 3 were $1,900.00; this item says $2,100.00, and the forecast goes on with that.", changed["Any Insurer"].Message);
        // Every second Friday from 9 January: 2, 16 and 30 October, 13 and 27 November, 11 and 25 December, and any from the days before the weeks that are read with them.
        Assert.StartsWith("The last ", changed["Any Employer"].Message);
        Assert.EndsWith("were $2,000.00; this item says $2,240.00, and the forecast goes on with that. If it was someone else's money, add that as recurring income too.", changed["Any Employer"].Message);
        Assert.Equal(2, changed.Count);

        // A second job's last two pays went to a new bank, and the item still has the old account. They would be 1,800 / 13 = 138.46 a week besides it.
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Second job", Kind = RecurringKind.Income, AccountId = everyday.Id, PersonId = home.Alex.Id, AmountCents = 900_00, CategoryId = (await home.AddCategoryAsync(CategoryKind.Income)).Id,
            Frequency = Frequency.Monthly, FirstDue = Day(2026, 10, 15), MatchText = "Second job",
        });
        var opened = home.NewAccount(opening: 1_00);
        (opened.Name, opened.Source) = ("New bank", BalanceSource.Transactions);
        var bank = await home.AddAsync(opened);
        await home.SpendAsync(everyday, Day(2026, 10, 15), 900_00, "Second job");
        foreach (var month in new[] { 11, 12 }) await home.SpendAsync(bank, Day(2026, month, 15), 900_00, "Second job");

        run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

        // It isn't counted besides the item, and is said, since it could be someone else's.
        var other = Assert.Single(run.Gaps, g => g.Kind is ForecastGapKind.OtherIncomeFromHistory or ForecastGapKind.IncomeFromHistory);
        Assert.Equal((ForecastGapKind.OtherIncomeFromHistory, 0), (other.Kind, other.WeeklyCents));
        Assert.StartsWith("$1,800.00 that came in these weeks looks like your recurring income at another amount or in another account, so it isn't counted besides it.", other.Message);

        async Task ItemAsync(string words, RecurringKind kind, long cents, Frequency frequency, Google.Type.Date first) =>
            await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = words, Kind = kind, AccountId = everyday.Id, PersonId = kind == RecurringKind.Income ? home.Alex.Id : "", AmountCents = cents,
                CategoryId = (await home.AddCategoryAsync(kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending)).Id, Frequency = frequency, FirstDue = first, MatchText = words,
            });
    }

    /// <summary>
    /// A monthly bill of $480 that was paid at $560 for three months, the last time a week ago. It used to be late then, and was paid again on the first day. One of the three that someone said will
    /// happen again counts as they said and not as the bill, so then only two of the three are the item's.
    /// </summary>
    [Fact]
    public async Task A_bill_paid_at_its_new_price_is_not_late_and_an_answer_is_left_alone()
    {
        await using var host = fixture.OnNewDatabase(Today);
        using var home = await CreateAsync(fixture, host);
        var request = home.NewAccount(opening: 90_000_00);
        request.Source = BalanceSource.Transactions;
        var everyday = await home.AddAsync(request);
        for (var day = Today.AddDays(-7 * 51); day < Today; day = day.AddDays(7)) await home.SpendAsync(everyday, Day(day.Year, day.Month, day.Day), -60_00, "Any Market");
        var paid = new List<Transaction>();
        for (var month = 1; month <= 12; month++) paid.Add(await home.SpendAsync(everyday, Day(2026, month, 21), month < 10 ? -480_00 : -560_00, "Any Box"));
        await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Any Box", Kind = RecurringKind.Bill, AccountId = everyday.Id, AmountCents = -480_00, CategoryId = (await home.AddCategoryAsync(CategoryKind.Spending)).Id,
            Frequency = Frequency.Monthly, FirstDue = Day(2026, 1, 21), MatchText = "Any Box",
        });

        var run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

        Assert.DoesNotContain(run.Gaps, g => g.Kind is ForecastGapKind.LatePaidFirst or ForecastGapKind.DueLeftOut);
        var changed = Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.ItemAmountChanged);
        Assert.Equal("The last 3 were $560.00; this item says $480.00, and the forecast goes on with that.", changed.Message);
        Assert.Equal(paid[^1].Id, changed.LatestTransactionId);
        Assert.Equal(60_00, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory).WeeklyCents);

        await home.PutAsync<PaymentAnswer>($"/prospera/v1/transactions/{paid[^2].Id}/answer", new SetPaymentAnswerRequest { TransactionId = paid[^2].Id, Kind = PaymentAnswerKind.Again });
        run = await home.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = 1 });

        // It counts as they said: 560 of 13 weeks more, 43.08.
        Assert.StartsWith("The last 2 were $560.00", Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.ItemAmountChanged).Message);
        Assert.Equal(103_08, Assert.Single(run.Gaps, g => g.Kind == ForecastGapKind.SpendingFromHistory).WeeklyCents);
    }
}
