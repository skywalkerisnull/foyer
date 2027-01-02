using System.Diagnostics;
using System.Globalization;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// PostgreSQL knows nothing about the rows of an import just made, or only what was there before it. Checking, confirming or
/// undoing one may not be slow because of that.
/// </summary>
[Collection(TimedCollection.Name)]
public class ImportSpeedTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    // Confirming takes about 1 s, and the others under 0.3 s. A plan that compares every row with every other takes far longer.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private const int Rows = 8000;
    private const int Transfers = 400;
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("csv", false)]
    [InlineData("ofx", false)]
    [InlineData("ofx", true)]
    public async Task Large_imports_are_quick_without_statistics(string format, bool hasOldStatistics)
    {
        await using var factory = fixture.OnNewDatabase();
        using var home = await CreateAsync(fixture, factory);
        var open = home.NewAccount();
        open.OpeningDate = Day(2020, 1, 1);
        var (account, other) = (await home.AddAsync(open), await home.AddAsync(open));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = Foyer.Tests.TheApp.AsTheOwner(scope.ServiceProvider.GetRequiredService<ProsperaDbContext>(), scope.ServiceProvider, "prospera");
        await db.Database.ExecuteSqlAsync($"ALTER TABLE transactions SET (autovacuum_enabled = false)", Ct);

        // Once each while there is little to read, so that starting up isn't timed.
        var small = await StartAsync(other, 0, 2);
        await PreviewAsync(small, timed: false);
        await UndoAsync(await ConfirmAsync(small, timed: false), timed: false);

        // What the account had before, outside the file's dates and without bank ids.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, occurrence)
            SELECT gen_random_uuid(), {Guid.Parse(account.Id)}, DATE '2020-01-02' + i % 700, -(100000 + i), 'Old ' || i, 'OLD ' || i, 'None', '', 1
            FROM generate_series(1, {Rows}) i
            """, Ct);
        if (hasOldStatistics) await db.Database.ExecuteSqlAsync($"ANALYZE transactions", Ct);

        var draft = await StartAsync(account, 0, Rows);
        Assert.Equal(Rows, (await PreviewAsync(draft)).Counts.NewRows);
        var done = await ConfirmAsync(draft);
        Assert.Equal(Rows, done.Result.Saved);

        // The same file again, and one with the same amounts a day later, each of which may be a duplicate.
        var again = await StartAsync(account, 0, Rows);
        Assert.Equal(Rows, (await PreviewAsync(again)).Counts.AlreadyImported);
        Assert.Equal(Rows, (await ConfirmAsync(again)).Result.AlreadyImported);
        Assert.Equal(Rows, (await PreviewAsync(await StartAsync(account, 1, Rows))).Counts.PossibleDuplicates);

        // Some of the rows become transfers.
        var importId = Guid.Parse(done.Id);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO transactions (id, account_id, date, amount_cents, description, match_text, categorised_by, note, occurrence, transfer_id)
            SELECT gen_random_uuid(), {Guid.Parse(other.Id)}, date, -amount_cents, description, match_text, 'None', '', occurrence, id
            FROM transactions WHERE import_id = {importId} ORDER BY amount_cents LIMIT {Transfers}
            """, Ct);
        await db.Database.ExecuteSqlAsync($"UPDATE transactions SET transfer_id = id WHERE import_id = {importId} AND id = ANY (ARRAY(SELECT transfer_id FROM transactions WHERE transfer_id IS NOT NULL))", Ct);
        Assert.Equal(2 * Transfers, await db.Transactions.CountAsync(t => t.TransferId != null, Ct));
        Assert.Equal(hasOldStatistics, await db.Database.SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM pg_stats WHERE tablename = 'transactions') AS \"Value\"").SingleAsync(Ct));

        Assert.Equal(ImportState.Undone, (await UndoAsync(done)).State);
        Assert.Equal((Rows + Transfers, 0), (await db.Transactions.CountAsync(Ct), await db.Transactions.CountAsync(t => t.TransferId != null, Ct)));

        Task<Import> StartAsync(Account into, int daysLater, int rows) => home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest
        {
            AccountId = into.Id, FileName = "bank." + format, Content = ByteString.CopyFromUtf8(File(format, daysLater, rows)),
        });
        Task<ImportPreview> PreviewAsync(Import import, bool timed = true) =>
            TimeAsync("preview", () => home.GetAsync<ImportPreview>($"/prospera/v1/imports/{import.Id}/preview"), timed);
        Task<Import> ConfirmAsync(Import import, bool timed = true) =>
            TimeAsync("confirm", () => home.PostAsync<Import>($"/prospera/v1/imports/{import.Id}:confirm", new ConfirmImportRequest { Version = import.Version }), timed);
        Task<Import> UndoAsync(Import import, bool timed = true) =>
            TimeAsync("undo", () => home.RemoveImportAsync(import, shared: true), timed);
    }

    /// <summary>Rows over about two years, each of its own amount.</summary>
    private static string File(string format, int daysLater, int rows)
    {
        var all = Enumerable.Range(0, rows).Select(i => (Date: new DateOnly(2024, 1, 2).AddDays((i % 700) + daysLater), Amount: "-" + (1000 + (i / 100m)).ToString("0.00", CultureInfo.InvariantCulture), Name: $"Shop {i} {daysLater}"));
        return format == "csv"
            ? "Date,Amount,Description\n" + string.Concat(all.Select(r => $"{r.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)},{r.Amount},{r.Name}\n"))
            : "OFXHEADER:100 <OFX><BANKACCTFROM><ACCTID>1</BANKACCTFROM><BANKTRANLIST>\n"
                + string.Concat(all.Select(r => $"<STMTTRN><DTPOSTED>{r.Date:yyyyMMdd}<TRNAMT>{r.Amount}<FITID>{r.Name}<NAME>{r.Name}</STMTTRN>\n")) + "</BANKTRANLIST></OFX>";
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
