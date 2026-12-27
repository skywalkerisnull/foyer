using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.IntegrationTests;

/// <summary>The import migrations run on a database with imports in it: a confirmed one, an open draft and a finished reconciliation.</summary>
[Collection(ProsperaCollection.Name)]
public class ImportFileFirstMigrationTests(ProsperaFixture fixture)
{
    private sealed record Kept(string FileName, Guid AccountId, string State, int SavedCount, DateOnly? PreviousOpeningDate, bool HasContent);

    [Fact]
    public async Task What_was_imported_being_imported_and_reconciled_stays_as_it_was()
    {
        var ct = TestContext.Current.CancellationToken;
        var connection = fixture.NewDatabase();
        await using var db = new ProsperaDbContext(new DbContextOptionsBuilder<ProsperaDbContext>().UseNpgsql(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261226161338_AddReconciliations", ct);
        var (account, done, draft, row, statement, person) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var file = "Date,Amount,Description\n03/02/2026,-5.00,Cafe\n"u8.ToArray();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounts (id, name, institution, kind, last_four, source, opening_date, opening_balance_cents)
            VALUES ({account}, 'Everyday', '', 'Transaction', '', 'Transactions', DATE '2026-01-01', 10000)
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO imports (id, account_id, file_name, format, state, created_by, created_at, content,
                previous_opening_date, previous_opening_balance_cents, new_opening_date, new_opening_balance_cents,
                saved_count, already_imported_count, duplicates_left_out_count, problem_count)
            VALUES
                ({done}, {account}, 'done.csv', 'Csv', 'Confirmed', {person}, now(), NULL, DATE '2026-02-01', 5000, DATE '2026-01-01', 10000, 1, 0, 0, 0),
                ({draft}, {account}, 'open.csv', 'Csv', 'Draft', {person}, now(), {file}, NULL, NULL, NULL, NULL, 0, 0, 0, 0)
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE imports SET csv_has_header = true, csv_date_column = 0, csv_amount_column = 1, csv_description_column = 2,
                csv_date_format = 'dd/MM/yyyy', csv_flip_signs = false WHERE id = {draft}
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, import_id, occurrence, is_split)
            VALUES ({row}, {account}, DATE '2026-01-15', -2500, 'Grocer', 'GROCER', 'None', '', {done}, 1, false)
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO reconciliations (id, account_id, statement_date, closing_cents, is_finished, revision, value_before_cents)
            VALUES ({statement}, {account}, DATE '2026-01-31', 7500, true, 0, NULL)
            """, ct);
        await db.Database.ExecuteSqlAsync($"INSERT INTO reconciliation_ticks (transaction_id, reconciliation_id) VALUES ({row}, {statement})", ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var imports = await db.Database.SqlQuery<Kept>($"""
            SELECT file_name AS "FileName", account_id AS "AccountId", state AS "State", saved_count AS "SavedCount",
                previous_opening_date AS "PreviousOpeningDate", content IS NOT NULL AS "HasContent"
            FROM imports ORDER BY file_name
            """).ToListAsync(ct);
        Assert.Equal([new("done.csv", account, "Confirmed", 1, new(2026, 2, 1), false), new("open.csv", account, "Draft", 0, null, true)], imports);

        // And the app of now reads them, and finishes the draft.
        await using var factory = new ProsperaFactory(connection, fixture.Issuer, new DateOnly(2026, 3, 1));
        using var home = await Household.CreateAsync(fixture, factory);
        var read = await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{done}");
        Assert.Equal((ImportState.Confirmed, 1), (read.Import.State, read.Keeping.Removed));
        var statements = (await home.GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{account}/reconciliation")).Finished;
        Assert.Equal((0, 75_00), (Assert.Single(statements).DifferenceCents, statements[0].ClosingCents));
        var preview = await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft}/preview");
        Assert.Equal(ImportRowState.New, Assert.Single(preview.Rows).State);
        var confirmed = await home.PostAsync<Import>($"/prospera/v1/imports/{draft}:confirm",
            new ConfirmImportRequest { Version = preview.Import.Version, PlanToken = preview.PlanToken });
        Assert.Equal((ImportState.Confirmed, 1), (confirmed.State, confirmed.Result.Saved));
        await db.Database.EnsureDeletedAsync(ct);
    }
}
