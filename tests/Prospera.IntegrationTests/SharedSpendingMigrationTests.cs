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
        await migrator.MigrateAsync("20261226173137_ImportAmounts", ct);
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

    [Fact]
    public async Task What_was_owed_at_the_start_is_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ProsperaDbContext(new DbContextOptionsBuilder<ProsperaDbContext>().UseNpgsql(fixture.NewDatabase()).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261226184433_AddSharedSpending", ct);
        var sam = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"INSERT INTO people (id, display_name, created_at) VALUES ({sam}, 'Sam', now())", ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO budgets (id, person_id, start_week, shared_from, owed_opening_cents)
            VALUES ({BudgetEntity.JointId}, NULL, DATE '2026-11-02', DATE '2026-11-09', 0), ({sam}, {sam}, DATE '2026-11-02', NULL, 30000)
            """, ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var kept = await db.OwedOpenings.SingleAsync(ct);
        Assert.Equal((new DateOnly(2026, 11, 9), BudgetEntity.JointId, sam, 300_00), (kept.From, kept.DebtorId, kept.CreditorId, kept.Cents));
        await db.Database.EnsureDeletedAsync(ct);
    }
}
