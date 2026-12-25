using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.Data;

namespace Prospera.IntegrationTests;

/// <summary>AddRecurringAmounts takes two columns out of a table with rows in it, so what they held must be in the new one.</summary>
[Collection(ProsperaCollection.Name)]
public class RecurringAmountsMigrationTests(ProsperaFixture fixture)
{
    private sealed record Amount(string Name, DateOnly FromDate, long AmountCents, bool Varies);

    [Fact]
    public async Task Every_item_keeps_its_amount()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ProsperaDbContext(new DbContextOptionsBuilder<ProsperaDbContext>().UseNpgsql(fixture.NewDatabase()).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261225123117_LetEnvelopesTakeOver", ct);
        var (from, to, income, spending) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var id in new[] { from, to })
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO accounts (id, name, institution, kind, last_four, source, opening_date, opening_balance_cents)
                VALUES ({id}, 'Account', '', 'Transaction', '', 'Transactions', DATE '2026-01-01', 0)
                """, ct);
        }

        await db.Database.ExecuteSqlAsync($"INSERT INTO categories (id, name, group_name, kind, archived) VALUES ({income}, 'In', 'Test', 'Income', false), ({spending}, 'Out', 'Test', 'Spending', false)", ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recurring_items (id, name, kind, account_id, other_account_id, category_id, amount_cents, varies, frequency, first_due, last_due, match_text) VALUES
                (gen_random_uuid(), 'Bill', 'Bill', {from}, NULL, {spending}, -8900, false, 'Monthly', DATE '2026-11-12', NULL, 'BILL'),
                (gen_random_uuid(), 'Pay', 'Income', {from}, NULL, {income}, 600334, true, 'Fortnightly', DATE '2026-12-03', NULL, 'PAY'),
                (gen_random_uuid(), 'Transfer', 'Transfer', {from}, {to}, NULL, -230000, false, 'Weekly', DATE '2025-01-31', DATE '2026-06-30', 'TRANSFER')
            """, ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var amounts = await db.Database.SqlQuery<Amount>($"""
            SELECT i.name AS "Name", a.from_date AS "FromDate", a.amount_cents AS "AmountCents", a.varies AS "Varies"
            FROM recurring_items i LEFT JOIN recurring_amounts a ON a.item_id = i.id ORDER BY i.name
            """).ToListAsync(ct);
        Assert.Equal([new("Bill", new(2026, 11, 12), -8900, false), new("Pay", new(2026, 12, 3), 600334, true), new("Transfer", new(2025, 1, 31), -230000, false)], amounts);
        // The model reads them too.
        Assert.Equal(-8900, (await db.RecurringItems.SingleAsync(i => i.Name == "Bill", ct)).AmountOn(new(2026, 12, 12)).AmountCents);
        await db.Database.EnsureDeletedAsync(ct);
    }
}
