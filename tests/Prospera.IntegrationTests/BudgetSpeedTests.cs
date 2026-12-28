using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Eighteen months of carry-over come from sums the database makes, never from reading every transaction.</summary>
[Collection(TimedCollection.Name)]
public class BudgetSpeedTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    // Aimed at 150 ms on a quiet machine. This leaves room for a busy one, and still fails when every row is read for each envelope.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
    private const int Rows = 20_000;

    [Fact]
    public async Task Eighteen_months_of_carry_over_are_read_quickly()
    {
        await using var scene = await BudgetScene.CreateAsync(fixture);
        var ct = TestContext.Current.CancellationToken;
        var joint = (await scene.Api.ListBudgetsAsync(ct)).Single(b => b.Id == BudgetScene.Joint);
        await scene.Api.UpdateBudgetAsync(new() { Id = joint.Id, StartWeek = Day(2025, 6, 30), Version = joint.Version }, ct);
        var categories = new List<Guid>();
        string first = "";
        for (var i = 0; i < 12; i++)
        {
            var category = await scene.Home.AddCategoryAsync();
            var envelope = await scene.Api.CreateEnvelopeAsync(new()
            {
                BudgetId = joint.Id, Name = $"Envelope {i}", Kind = EnvelopeKind.Spending, WeeklyCents = 10000, StartWeek = Day(2025, 6, 30), CategoryIds = { category.Id },
            }, ct);
            categories.Add(Guid.Parse(category.Id));
            if (i == 0) first = envelope.Id;
        }

        for (var i = 0; i < 12; i++)
        {
            await scene.Api.CreateRecurringItemAsync(new()
            {
                Name = $"Bill {i}", Kind = RecurringKind.Bill, AccountId = scene.Card.Id, CategoryId = categories[i].ToString(), AmountCents = -5000 - i, Frequency = Frequency.Weekly,
                FirstDue = Day(2025, 7, 1 + i), MatchText = $"row {i}",
            }, ct);
        }

        // Once each while there is nothing to read, so that starting up isn't timed.
        await ReadAsync(timed: false);
        // From 1 July 2025, 540 days of 37 or 38 rows. One in thirteen has no category; the others come to 186452355 cents.
        var (card, ids) = (Guid.Parse(scene.Card.Id), categories.ToArray());
        await fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, category_id, categorised_by, note, occurrence)
            SELECT gen_random_uuid(), {card}, DATE '2025-07-01' + i % 540, -(100 + i), 'Row ' || i, 'ROW ' || i,
                ({ids}::uuid[])[i % 13 + 1], CASE WHEN i % 13 = 12 THEN 'None' ELSE 'Person' END, '', 1
            FROM generate_series(0, {Rows - 1}) i
            """, ct), scene.Host);

        var month = await ReadAsync(timed: true);

        // The 550 days from 30 June 2025 to 31 December 2026 are 78 weeks and 4 days: 780000 + 5714 for each envelope.
        Assert.Equal(186_452_355, 12 * 785_714 - month.Envelopes.Sum(e => e.LeftCents));

        async Task<BudgetPeriod> ReadAsync(bool timed)
        {
            await TimeAsync("week", () => scene.WeekAsync(), timed);
            await TimeAsync("suggestions", () => scene.Api.SuggestEnvelopesAsync(joint.Id, ct), timed);
            await TimeAsync("safe to spend", () => scene.Api.GetSafeToSpendAsync(joint.Id, ct), timed);
            await TimeAsync("envelope", () => scene.Api.GetEnvelopeAsync(new() { Id = first }, ct), timed);
            return await TimeAsync("month", () => scene.MonthAsync(), timed);
        }
    }

    private static async Task<T> TimeAsync<T>(string what, Func<Task<T>> call, bool timed)
    {
        var watch = Stopwatch.StartNew();
        var answer = await call();
        TestContext.Current.TestOutputHelper?.WriteLine($"{what}: {watch.ElapsedMilliseconds} ms");
        Assert.True(!timed || watch.Elapsed < Limit, $"{what} took {watch.Elapsed.TotalSeconds:0.0} s");
        return answer;
    }
}
