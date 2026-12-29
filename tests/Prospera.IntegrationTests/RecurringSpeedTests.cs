using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Recurring;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Bills that come seldom are looked for over four years. Pages ask for them at each visit, so it is done once for each change and may not take long even then.</summary>
[Collection(TimedCollection.Name)]
public class RecurringSpeedTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);
    /// <summary>About eight a day.</summary>
    private const int Rows = 12_000;
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Four_years_of_transactions_are_read_once_for_each_change()
    {
        await using var factory = fixture.OnNewDatabase(new DateOnly(2026, 12, 25));
        using var home = await CreateAsync(fixture, factory);
        var opened = home.NewAccount();
        opened.OpeningDate = Day(2022, 1, 1);
        var (account, category) = (await home.AddAsync(opened), await home.AddCategoryAsync());
        // Thirty that nothing has paid, so each is looked for before its first date.
        for (var i = 0; i < 30; i++)
        {
            await home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = $"Bill {i}", Kind = RecurringKind.Bill, AccountId = account.Id, CategoryId = category.Id, AmountCents = -100_00 - i, Frequency = Frequency.Yearly, FirstDue = Day(2027, 1, 1 + i % 28), MatchText = $"Bill {i} x",
            });
        }

        // Once while there is little to read, so that starting up isn't timed.
        await AskAsync(timed: false);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        // Two hundred shops with uneven amounts, and a bill every year.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, occurrence)
            SELECT gen_random_uuid(), {Guid.Parse(account.Id)}, DATE '2022-12-26' + i % 1460, -(1000 + (i * 7919) % 20000), 'Shop ' || i % 200, 'SHOP ' || i % 200, 'None', '', 1
            FROM generate_series(1, {Rows}) i
            UNION ALL
            SELECT gen_random_uuid(), {Guid.Parse(account.Id)}, make_date(2022 + i, 2, 10), -90000, 'Car rego', 'CAR REGO', 'None', '', 1 FROM generate_series(1, 4) i
            """, Ct);

        var (suggestions, _) = await AskAsync(timed: true);
        Assert.Contains(suggestions, s => (s.MatchText, s.Frequency) == ("CAR REGO", Frequency.Yearly));

        // The very same answer until something changes.
        var first = await FoundAsync();
        Assert.Same(first, await FoundAsync());
        await home.SpendAsync(account, Day(2026, 12, 24), -5_00, "Something else");
        Assert.NotSame(first, await FoundAsync());

        async Task<IReadOnlyList<FoundSuggestion>> FoundAsync()
        {
            await using var each = factory.Services.CreateAsyncScope();
            return await each.ServiceProvider.GetRequiredService<RecurringSuggestions>().FindAsync(Ct);
        }

        async Task<(IReadOnlyList<RecurringSuggestion>, IReadOnlyList<ComingBill>)> AskAsync(bool timed)
        {
            var found = (await TimeAsync("suggestions", () => home.GetAsync<ListRecurringSuggestionsResponse>("/prospera/v1/recurring/suggestions"), timed)).Suggestions;
            await TimeAsync("items", () => home.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring"), timed);
            await using var each = factory.Services.CreateAsyncScope();
            return (found, await TimeAsync("coming bills", () => each.ServiceProvider.GetRequiredService<ComingBills>().FindAsync(Ct), timed));
        }
    }

    private static async Task<T> TimeAsync<T>(string what, Func<Task<T>> call, bool timed)
    {
        var watch = Stopwatch.StartNew();
        var answer = await call();
        if (timed) TestContext.Current.TestOutputHelper?.WriteLine($"{what}: {watch.ElapsedMilliseconds} ms");
        Assert.True(!timed || watch.Elapsed < Limit, $"{what} took {watch.Elapsed.TotalSeconds:0.0} s");
        return answer;
    }
}
