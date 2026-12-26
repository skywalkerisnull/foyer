using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.Data;

namespace Prospera.IntegrationTests;

/// <summary>AddSharedSpending says nothing about what is already stored: no link was undone, and nothing is for anyone.</summary>
[Collection(ProsperaCollection.Name)]
public class SharedSpendingMigrationTests(ProsperaFixture fixture)
{
    [Fact]
    public async Task What_is_stored_can_be_read_and_says_nothing_new()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ProsperaDbContext(new DbContextOptionsBuilder<ProsperaDbContext>().UseNpgsql(fixture.NewDatabase()).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261226164822_ImportFileFirst", ct);
        var (account, row) = (Guid.NewGuid(), Guid.NewGuid());
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounts (id, name, institution, kind, last_four, source, opening_date, opening_balance_cents)
            VALUES ({account}, 'Account', '', 'Transaction', '', 'Transactions', DATE '2026-01-01', 0)
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, occurrence, is_split)
            VALUES ({row}, {account}, DATE '2026-02-01', -500, 'Shop', 'SHOP', 'None', '', 1, false)
            """, ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var stored = await db.Transactions.SingleAsync(ct);
        Assert.Equal((LinkSource.None, "", ForSource.None, Settling.None, null, null), (stored.LinkedBy, stored.LinkedReason, stored.ForChosenBy, stored.Settling, stored.ForBudgetId, stored.SettledBy));
        Assert.Equal(1, await db.Transactions.CountAsync(t => t.LinkedBy == LinkSource.None && t.ForChosenBy == ForSource.None && t.Settling == Settling.None, ct));
        await db.Database.EnsureDeletedAsync(ct);
    }
}
