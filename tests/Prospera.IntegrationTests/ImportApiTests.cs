using System.Text;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Imports;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

public class ImportApiTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>
{
    private const string Header = "Date,Amount,Description,Balance\n";
    private const string February = Header + "03/02/2026,-20.00,Corner store,80.00\n04/02/2026,-5.00,Coffee,75.00\n04/02/2026,-5.00,Coffee,70.00\n";

    private static StartImportRequest File(Account account, string text, string name = "bank.csv") =>
        new() { AccountId = account.Id, FileName = name, Content = ByteString.CopyFromUtf8(text) };

    private static Task<Import> StartAsync(Household home, Account account, string text, string name = "bank.csv") =>
        home.PostAsync<Import>("/prospera/v1/imports", File(account, text, name));

    private static Task<ImportPreview> PreviewAsync(Household home, Import draft) => home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");

    private static ConfirmImportRequest Confirm(Import draft, OpeningBalance? opening = null, params int[] lines) =>
        new() { Version = draft.Version, NewOpening = opening, IncludeLines = { lines } };

    private static Task<Import> ConfirmAsync(Household home, Import draft, OpeningBalance? opening = null, params int[] lines) =>
        home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft, opening, lines));

    private static async Task<Import> ImportAsync(Household home, Account account, string text, string name = "bank.csv") =>
        await ConfirmAsync(home, await StartAsync(home, account, text, name));

    private static async Task<HttpResponseMessage> UndoRawAsync(Household home, Import import) =>
        await home.PostRawAsync($"/prospera/v1/imports/{import.Id}:undo", await home.RemovalAsync(import));

    private static Task<Import> UndoAsync(Household home, Import import) => home.RemoveImportAsync(import);

    private Task<ImportEntity> RowAsync(Import import) =>
        fixture.WithDatabaseAsync(db => db.Imports.AsNoTracking().SingleAsync(i => i.Id == Guid.Parse(import.Id)));

    private static string? Field(System.Text.Json.JsonElement refusal) =>
        refusal.GetProperty("details")[0].GetProperty("fieldViolations")[0].GetProperty("field").GetString();

    [Fact]
    public async Task Preview_shows_every_state_and_checks_the_balance()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 100_00);
        await home.SpendAsync(account, Day(2026, 2, 3), -20_00, "corner  STORE");
        var typed = await home.SpendAsync(account, Day(2026, 2, 5), -5_00, "Typed in");

        var draft = await StartAsync(home, account, February + "nonsense,1.00,x,\n");
        var preview = await PreviewAsync(home, draft);

        Assert.Equal(
            [(2, ImportRowState.AlreadyImported), (3, ImportRowState.PossibleDuplicate), (4, ImportRowState.New), (5, ImportRowState.Problem)],
            preview.Rows.Select(r => (r.Line, r.State)));
        Assert.Equal(typed.Id, preview.Rows[1].Similar.Id);
        Assert.NotEmpty(preview.Rows[3].Problem);
        Assert.Equal(new ImportCounts { NewRows = 1, AlreadyImported = 1, PossibleDuplicates = 1, Problems = 1 }, preview.Counts);
        // The typed one is a day after the file ends, so the difference is the possible duplicate that isn't chosen.
        Assert.Equal(new ImportBalanceCheck
        {
            AsOf = Day(2026, 2, 4), BalanceNowCents = 80_00, NewRowsCents = -5_00, BalanceAfterCents = 75_00, FileBalanceCents = 70_00, DifferenceCents = -5_00,
        }, preview.BalanceCheck);
        Assert.Equal((false, false), (preview.FirstImport, preview.OpeningRequired));
        Assert.Equal(["Date", "Amount", "Description", "Balance"], preview.Columns.Select(c => c.Name));
        Assert.Equal("dd/MM/yyyy", preview.Mapping.DateFormat);
        Assert.Equal(2, (await home.TransactionsAsync(account)).Count); // nothing saved yet

        var done = await ConfirmAsync(home, draft, null, 3);
        Assert.Equal(new ImportResult { Saved = 2, AlreadyImported = 1, Problems = 1 }, done.Result);
        Assert.Equal(4, (await home.TransactionsAsync(account)).Count);
    }

    [Fact]
    public async Task First_import_offers_the_opening_the_file_implies()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 42);

        var draft = await StartAsync(home, account, February);
        var preview = await PreviewAsync(home, draft);

        Assert.True(preview is { FirstImport: true, OpeningRequired: false });
        Assert.Equal(new OpeningBalance { Date = Day(2026, 2, 3), BalanceCents = 100_00 }, preview.SuggestedOpening);
        Assert.Equal((70_00, 70_00 - (42 - 30_00)), (preview.BalanceCheck.FileBalanceCents, preview.BalanceCheck.DifferenceCents));
        // Offered, never applied by itself.
        await ConfirmAsync(home, draft);
        Assert.Equal(42, (await home.AccountAsync(account.Id)).OpeningBalanceCents);
    }

    [Fact]
    public async Task Same_file_twice_adds_nothing()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();

        var first = await ImportAsync(home, account, February);
        var second = await ImportAsync(home, account, February);

        Assert.Equal(new ImportResult { Saved = 3 }, first.Result);
        Assert.Equal(new ImportResult { AlreadyImported = 3 }, second.Result);
        Assert.Equal(3, (await home.TransactionsAsync(account)).Count);
        Assert.All(await home.TransactionsAsync(account), t => Assert.True(t.Imported));
    }

    [Fact]
    public async Task Overlapping_files_add_only_the_new_rows()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await ImportAsync(home, account, Header + "03/02/2026,-20.00,Corner store,80.00\n04/02/2026,-5.00,Coffee,75.00\n");

        var second = await ImportAsync(home, account, Header + "04/02/2026,-5.00,Coffee,75.00\n04/02/2026,-5.00,Coffee,70.00\n05/02/2026,-1.00,Bus,69.00\n");

        Assert.Equal(new ImportResult { Saved = 2, AlreadyImported = 1 }, second.Result);
        Assert.Equal(-31_00, (await home.AccountAsync(account.Id)).BalanceCents);
    }

    [Fact]
    public async Task Two_confirms_at_once_import_once()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var draft = await StartAsync(home, account, February);
        var sameFile = await StartAsync(home, account, February);

        var answers = await Task.WhenAll(ConfirmAsync(home, draft), ConfirmAsync(home, draft), ConfirmAsync(home, sameFile));

        Assert.Equal(answers[0], answers[1]);
        Assert.Equal(3, answers[0].Result.Saved + answers[2].Result.Saved);
        Assert.Equal(3, (await home.TransactionsAsync(account)).Count);
        Assert.Single(await home.ChangesAsync(draft.Id));
    }

    [Fact]
    public async Task Rows_left_out_are_counted_and_offered_again()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        const string threeCoffees = Header + "04/02/2026,-5.00,Coffee,\n04/02/2026,-5.00,Coffee,\n04/02/2026,-5.00,Coffee,\n05/02/2026,-1.00,Bus,\n";
        var draft = await StartAsync(home, account, threeCoffees);

        // The first of three identical rows, so the two saved must be numbered again from 1.
        var done = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version, ExcludeLines = { 2, 5 } });

        Assert.Equal(new ImportResult { Saved = 2, LeftOut = 2 }, done.Result);
        Assert.Equal(done.Result, Assert.Single((await home.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={account.Id}")).Imports).Result);
        var occurrences = await OccurrencesAsync();
        Assert.Equal([1, 2], occurrences);

        var again = await StartAsync(home, account, threeCoffees);
        Assert.Equal(
            [ImportRowState.AlreadyImported, ImportRowState.AlreadyImported, ImportRowState.New, ImportRowState.New],
            (await PreviewAsync(home, again)).Rows.Select(r => r.State));
        Assert.Equal(new ImportResult { Saved = 2, AlreadyImported = 2 }, (await ConfirmAsync(home, again)).Result);
        occurrences = await OccurrencesAsync();
        Assert.Equal([1, 1, 2, 3], occurrences);

        Task<List<int>> OccurrencesAsync() => fixture.WithDatabaseAsync(db =>
            db.Transactions.Where(t => t.AccountId == Guid.Parse(account.Id)).Select(t => t.Occurrence).OrderBy(o => o).ToListAsync());
    }

    [Fact]
    public async Task Only_new_rows_can_be_left_out_and_not_all_of_them()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await home.SpendAsync(account, Day(2026, 2, 3), -20_00, "Corner store");
        await home.SpendAsync(account, Day(2026, 2, 5), -5_00, "Typed in");
        // Line 2 is in the account, 3 is a possible duplicate, 4 is new and 5 is a problem.
        var draft = await StartAsync(home, account, February + "nonsense,1.00,x,\n");

        await RefusedAsync([], [2]);
        await RefusedAsync([], [3]);
        await RefusedAsync([], [5]);
        await RefusedAsync([], [99]);
        await RefusedAsync([4], [4]);
        Assert.Contains("Nothing to import", await RefusedAsync([], [4]));
        Assert.Equal(2, (await home.TransactionsAsync(account)).Count);

        var done = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version, IncludeLines = { 3 }, ExcludeLines = { 4 } });
        Assert.Equal(new ImportResult { Saved = 1, AlreadyImported = 1, Problems = 1, LeftOut = 1 }, done.Result);

        async Task<string> RefusedAsync(int[] include, int[] exclude)
        {
            var refusal = await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm",
                new ConfirmImportRequest { Version = draft.Version, IncludeLines = { include }, ExcludeLines = { exclude } }).AssertRefusedAsync(StatusCode.InvalidArgument);
            Assert.Equal("exclude_lines", Field(refusal));
            return refusal.GetRawText();
        }
    }

    [Fact]
    public async Task Leaving_out_the_rows_before_the_opening_needs_no_new_one()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount();
        request.OpeningDate = Day(2026, 2, 4);
        var account = await home.AddAsync(request);
        var draft = await StartAsync(home, account, February);

        var done = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version, ExcludeLines = { 2 } });

        Assert.Equal((2, 1, false), (done.Result.Saved, done.Result.LeftOut, done.MovedOpening));
    }

    [Fact]
    public async Task Failed_confirm_saves_nothing()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var draft = await StartAsync(home, account, February);
        // Fails in the database itself, on the last row: the opening, the rows and the draft must all stay as they were.
        await fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlRawAsync(
            """
            CREATE FUNCTION fail_import() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'no'; END $$;
            CREATE TRIGGER fail_import BEFORE UPDATE ON imports FOR EACH ROW EXECUTE FUNCTION fail_import();
            """));
        try
        {
            using var failed = await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft, new OpeningBalance { Date = Day(2026, 2, 1), BalanceCents = 7 }));
            Assert.Equal(System.Net.HttpStatusCode.InternalServerError, failed.StatusCode);
        }
        finally
        {
            await fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_import ON imports; DROP FUNCTION fail_import();"));
        }

        Assert.Empty(await home.TransactionsAsync(account));
        Assert.Equal(account, await home.AccountAsync(account.Id));
        Assert.Empty(await home.ChangesAsync(draft.Id));
        Assert.Equal(3, (await ConfirmAsync(home, draft)).Result.Saved);
    }

    [Fact]
    public async Task Content_is_gone_after_confirm_discard_and_24_hours()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var (confirmed, discarded, old, recent) = (await StartAsync(home, account, February), await StartAsync(home, account, February),
            await StartAsync(home, account, February), await StartAsync(home, account, February));
        Assert.NotNull((await RowAsync(old)).Content);

        await ConfirmAsync(home, confirmed);
        await home.PostAsync<DiscardImportResponse>($"/prospera/v1/imports/{discarded.Id}:discard", new DiscardImportRequest());
        await fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.Id == Guid.Parse(old.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25))));
        await ImportDraftCleaner.CleanAsync(fixture.Factory.Services, TestContext.Current.CancellationToken);

        Assert.All([await RowAsync(confirmed), await RowAsync(discarded), await RowAsync(old)], i => Assert.Null(i.Content));
        Assert.NotNull((await RowAsync(recent)).Content);
        Assert.Equal(ImportState.Discarded, (await RowAsync(old)).State);
        await home.PostRawAsync($"/prospera/v1/imports/{old.Id}:confirm", Confirm(old)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/prospera/v1/imports/{confirmed.Id}:discard", new DiscardImportRequest()).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Equal([recent.Id, confirmed.Id], (await home.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={account.Id}")).Imports.Select(i => i.Id));
    }

    [Fact]
    public async Task Rows_before_opening_need_a_new_opening()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(opening: 500);
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        var draft = await StartAsync(home, account, February);

        var preview = await PreviewAsync(home, draft);
        Assert.True(preview.OpeningRequired);
        Assert.Equal((3, Day(2026, 2, 3)), (preview.RowsBeforeOpening, preview.EarliestDate));
        Assert.Equal(100_00, preview.SuggestedOpening.BalanceCents);
        Assert.Null(preview.BalanceCheck);
        Assert.All(preview.Rows, r => Assert.True(r.BeforeOpening));
        Assert.Equal("new_opening", Field(await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft)).AssertRefusedAsync(StatusCode.InvalidArgument)));
        Assert.Equal("new_opening", Field(await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft, new OpeningBalance { Date = Day(2026, 2, 4) }))
            .AssertRefusedAsync(StatusCode.InvalidArgument)));

        var done = await ConfirmAsync(home, draft, new OpeningBalance { Date = Day(2026, 2, 1), BalanceCents = 90_00 });

        Assert.True(done.MovedOpening);
        account = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 2, 1), 90_00, 60_00), (account.OpeningDate, account.OpeningBalanceCents, account.BalanceCents));
        Assert.Equal(["changed", "created"], (await home.ChangesAsync(account.Id)).Select(c => c.Action));
    }

    [Fact]
    public async Task Undo_restores_the_opening()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(opening: 500);
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        var category = await home.AddCategoryAsync();
        var done = await ConfirmAsync(home, await StartAsync(home, account, February), new OpeningBalance { Date = Day(2026, 2, 1), BalanceCents = 1 });
        var row = (await home.TransactionsAsync(account))[0];
        await home.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { row.Id }, CategoryId = category.Id });
        Assert.Equal(1, (await home.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={account.Id}")).Imports.Single().CategorisedCount);

        var undone = await UndoAsync(home, done);

        Assert.Equal((ImportState.Undone, 0), (undone.State, undone.CategorisedCount));
        Assert.Equal(undone, await UndoAsync(home, done)); // a double click
        Assert.Empty(await home.TransactionsAsync(account));
        account = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 3, 1), 500), (account.OpeningDate, account.OpeningBalanceCents));
        Assert.Equal(["undone", "confirmed"], (await home.ChangesAsync(done.Id)).Select(c => c.Action));
        // The file can be brought in again.
        Assert.Equal(3, (await PreviewAsync(home, await StartAsync(home, account, February))).Counts.NewRows);
    }

    /// <summary>What a person says the balance is always wins: the import takes its own move back, and not the correction.</summary>
    [Fact]
    public async Task Removing_goes_back_to_the_earlier_opening_date_and_keeps_a_balance_corrected_since()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount();
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        await home.SpendAsync(account, Day(2026, 3, 5), -10_00);
        var done = await ConfirmAsync(home, await StartAsync(home, account, February), new OpeningBalance { Date = Day(2026, 2, 1) });
        await CorrectAsync(home, account, 60_00);

        var keeping = (await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{done.Id}")).Keeping;
        await UndoAsync(home, done);

        Assert.Equal((true, false, 60_00L, 60_00L), (keeping.OpeningRestored, keeping.OpeningStays, keeping.BalanceBeforeCents, keeping.BalanceAfterCents));
        var after = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 3, 1), 70_00L, 60_00L), (after.OpeningDate, after.OpeningBalanceCents, after.BalanceCents));
    }

    /// <summary>Two that each moved it, and a correction before, between or after them, taken out in either order.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public async Task A_corrected_balance_stays_whichever_import_goes_first(int after, bool latestFirst)
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount();
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        var february = await ConfirmAsync(home, await StartAsync(home, account, February), new OpeningBalance { Date = Day(2026, 2, 1) });
        if (after == 1) await CorrectAsync(home, account, 60_00);
        // Its opening leads up to the one there is, as a bank's balances do.
        var there = (await home.AccountAsync(account.Id)).OpeningBalanceCents;
        var january = await ConfirmAsync(home, await StartAsync(home, account, Header + "10/01/2026,-9.00,Earlier,\n10/02/2026,-4.00,Between,\n"), new OpeningBalance { Date = Day(2026, 1, 1), BalanceCents = there + 9_00 });
        if (after == 2) await CorrectAsync(home, account, 60_00);

        foreach (var import in latestFirst ? new[] { january, february } : [february, january]) await UndoAsync(home, import);

        var left = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 3, 1), 60_00L, 60_00L), (left.OpeningDate, left.OpeningBalanceCents, left.BalanceCents));
    }

    /// <summary>One that moved nothing, with a row from before the old opening, that the person had or hadn't seen when they said what the balance was.</summary>
    [Theory]
    [InlineData(true, true, 60_00)]
    [InlineData(true, false, 60_00)]
    [InlineData(false, true, 60_00)]
    [InlineData(false, false, 60_00)]
    public async Task An_import_that_moved_nothing_is_no_part_of_a_balance_corrected_without_it(bool seen, bool moverFirst, long expected)
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(opening: 100_00);
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        var mover = await ConfirmAsync(home, await StartAsync(home, account, February), new OpeningBalance { Date = Day(2026, 2, 1), BalanceCents = 130_00 });
        if (!seen) await CorrectAsync(home, account, 60_00);
        var plain = await ImportAsync(home, account, Header + "11/02/2026,-4.00,Later,\n");
        if (seen) await CorrectAsync(home, account, 60_00);

        foreach (var import in moverFirst ? new[] { mover, plain } : [plain, mover]) await UndoAsync(home, import);

        var left = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 3, 1), expected), (left.OpeningDate, left.BalanceCents));
    }

    [Fact]
    public async Task A_row_added_by_hand_since_is_no_part_of_the_corrected_balance_whatever_is_removed_meanwhile()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(opening: 100_00);
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        var mover = await ConfirmAsync(home, await StartAsync(home, account, February), new OpeningBalance { Date = Day(2026, 2, 1), BalanceCents = 130_00 });
        await CorrectAsync(home, account, 60_00);
        var april = await ImportAsync(home, account, Header + "08/04/2026,-7.00,Unrelated,\n");
        var typed = await home.SpendAsync(account, Day(2026, 2, 11), -4_00);
        await UndoAsync(home, april);
        (await home.DeleteRawAsync($"/prospera/v1/transactions/{typed.Id}")).EnsureSuccessStatusCode();

        await UndoAsync(home, mover);

        Assert.Equal(60_00, (await home.AccountAsync(account.Id)).BalanceCents);
    }

    /// <summary>Anything in any order, against what it should come to: what the person last said, and what came or went since after the old opening.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task In_any_order_the_balance_comes_to_what_was_said_and_what_came_since(int seed)
    {
        var random = new Random(seed);
        using var home = await CreateAsync(fixture);
        var opened = new DateOnly(2026, 3, 1);
        var request = home.NewAccount(opening: 100_00);
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        // What the account had on its first opening's day, as last said, and what is dated from then on.
        long level = 100_00;
        var said = new List<string>();
        var imports = new List<(Import Import, long Since)>();
        var typed = new List<(Transaction Row, long Since)>();
        long Since() => imports.Sum(i => i.Since) + typed.Sum(t => t.Since);

        for (var step = 0; step < 14; step++)
        {
            var (now, cents) = (await home.AccountAsync(account.Id), -(step * 100L + random.Next(1, 99))); // no two alike, which would be asked about
            var from = new DateOnly(now.OpeningDate.Year, now.OpeningDate.Month, now.OpeningDate.Day);
            // None from before the opening there is, unless it's the one that moves it.
            var day = from.AddDays(random.Next(0, new DateOnly(2026, 4, 30).DayNumber - from.DayNumber));
            switch (random.Next(5))
            {
                case 0 when from > new DateOnly(2025, 12, 1):
                    // As a bank has it: the balances lead up to the ones there are.
                    day = from.AddDays(-random.Next(2, 20));
                    var start = day.AddDays(-1);
                    imports.Add((await ConfirmAsync(home, await StartAsync(home, account, Row(step, day, cents)), new OpeningBalance { Date = Day(start.Year, start.Month, start.Day), BalanceCents = now.OpeningBalanceCents - cents }), 0));
                    said.Add($"moved to {start}");
                    break;
                case 1:
                    imports.Add((await ImportAsync(home, account, Row(step, day, cents)), day < opened ? 0 : cents));
                    said.Add($"imported {day}");
                    break;
                case 2:
                    typed.Add((await home.SpendAsync(account, Day(day.Year, day.Month, day.Day), cents, $"Typed {step}"), day < opened ? 0 : cents));
                    said.Add($"typed {day}");
                    break;
                case 3:
                    var balance = random.Next(-500, 500) * 100L;
                    await CorrectAsync(home, account, balance);
                    level = balance - Since();
                    said.Add($"corrected to {balance}");
                    break;
                case 4 when imports.Count > 0 && typed.All(t => t.Since != 0): // a row typed before the old opening keeps the one there is for good
                    await RemoveAsync(random.Next(imports.Count));
                    break;
                case 4 when typed.Count > 0:
                    await DeleteAsync(random.Next(typed.Count));
                    break;
            }
        }

        while (typed.Count > 0) await DeleteAsync(random.Next(typed.Count));
        while (imports.Count > 0) await RemoveAsync(random.Next(imports.Count));

        var left = await home.AccountAsync(account.Id);
        Assert.True((Day(2026, 3, 1), level).Equals((left.OpeningDate, left.BalanceCents)), $"{left.OpeningDate} {left.BalanceCents}, not {level}: {string.Join(", ", said)}");

        static string Row(int step, DateOnly day, long cents) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Header}{day:dd/MM/yyyy},{cents / 100m:0.00},Row {(char)('A' + step)},\n");

        async Task RemoveAsync(int at)
        {
            await UndoAsync(home, imports[at].Import);
            imports.RemoveAt(at);
            said.Add($"removed import {at}");
        }

        async Task DeleteAsync(int at)
        {
            (await home.DeleteRawAsync($"/prospera/v1/transactions/{typed[at].Row.Id}")).EnsureSuccessStatusCode();
            typed.RemoveAt(at);
            said.Add($"deleted typed {at}");
        }
    }

    [Fact]
    public async Task Removing_leaves_an_opening_whose_date_a_person_changed_since()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount();
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        var done = await ConfirmAsync(home, await StartAsync(home, account, February), new OpeningBalance { Date = Day(2026, 2, 1) });
        var edit = Edit(await home.AccountAsync(account.Id));
        (edit.OpeningDate, edit.OpeningBalanceCents) = (Day(2026, 1, 15), 100_00);
        await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);

        var keeping = (await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{done.Id}")).Keeping;
        await UndoAsync(home, done);

        Assert.Equal((false, true), (keeping.OpeningRestored, keeping.OpeningStays));
        var after = await home.AccountAsync(account.Id);
        Assert.Equal((Day(2026, 1, 15), 100_00L), (after.OpeningDate, after.OpeningBalanceCents));
    }

    /// <summary>As "Correct the balance" on the account's page does.</summary>
    private static async Task CorrectAsync(Household home, Account account, long balance)
    {
        var now = await home.AccountAsync(account.Id);
        var edit = Edit(now);
        edit.OpeningBalanceCents += balance - now.BalanceCents;
        await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);
    }

    [Fact]
    public async Task Removing_leaves_the_opening_when_something_else_is_dated_before_the_old_one()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount();
        request.OpeningDate = Day(2026, 3, 1);
        var account = await home.AddAsync(request);
        var done = await ConfirmAsync(home, await StartAsync(home, account, February), new OpeningBalance { Date = Day(2026, 2, 1) });
        await ImportAsync(home, account, Header + "10/02/2026,-9.00,Later,\n");

        await UndoAsync(home, done);

        Assert.Equal(new long[] { -9_00 }, (await home.TransactionsAsync(account)).Select(t => t.AmountCents));
        Assert.Equal(Day(2026, 2, 1), (await home.AccountAsync(account.Id)).OpeningDate);
    }

    [Fact]
    public async Task Undo_unlinks_transfers()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var done = await ImportAsync(home, account, Header + "03/02/2026,-6543.21,To savings,\n");
        var paid = Assert.Single(await home.TransactionsAsync(account));
        var received = await home.SpendAsync(await home.AddAsync(AccountKind.Savings), Day(2026, 2, 3), 6543_21);
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = paid.Id, InId = received.Id });

        await UndoAsync(home, done);

        // Still a transfer from the account, which no longer has its side of it.
        Assert.Equal((account.Id, ""), ((await home.ReadAsync(received)).TransferAccountId, (await home.ReadAsync(received)).TransferTransactionId));
    }

    [Fact]
    public async Task Removing_from_a_closed_account_that_would_be_left_with_a_balance_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 30_00);
        var done = await ImportAsync(home, account, February);
        var draft = await StartAsync(home, account, February);
        await home.CloseAsync(await home.AccountAsync(account.Id));

        await UndoRawAsync(home, done).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync("/prospera/v1/imports", File(account, February)).AssertRefusedAsync(StatusCode.FailedPrecondition);
    }

    [Fact]
    public async Task Stored_descriptions_hold_no_account_numbers()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();

        var draft = await StartAsync(home, account, "03/02/2026,-250000.00,Transfer 062-000 12345678,12345678\n", "062-000 12345678.csv");
        var preview = await PreviewAsync(home, draft);
        await ConfirmAsync(home, draft);

        Assert.DoesNotContain("12345678", preview.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("062-000", preview.ToString(), StringComparison.Ordinal);
        Assert.Contains("-250000.00", preview.Columns[1].Samples);
        Assert.Equal("Transfer 5678", Assert.Single(await home.TransactionsAsync(account)).Description);
    }

    [Fact]
    public async Task Mapping_is_remembered_after_confirm()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var draft = await StartAsync(home, account, "05/02/2026,1.00,Shop,Suburb\n");
        var preview = await PreviewAsync(home, draft);
        var mapping = preview.Mapping.Clone();
        (mapping.DescriptionColumn, mapping.FlipSigns, mapping.DateFormat) = (3, true, "MM/dd/yyyy");
        var url = $"/prospera/v1/imports/{draft.Id}/mapping";

        var changed = await home.PutAsync<ImportPreview>(url, new SetCsvMappingRequest { Version = preview.Import.Version, Mapping = mapping });
        Assert.Equal((Day(2026, 5, 2), -100, "Suburb"), (changed.Rows[0].Date, changed.Rows[0].AmountCents, changed.Rows[0].Description));
        await home.PutRawAsync(url, new SetCsvMappingRequest { Version = preview.Import.Version, Mapping = mapping }).AssertRefusedAsync(StatusCode.Aborted);
        await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft)).AssertRefusedAsync(StatusCode.Aborted);

        // A draft's mapping is its own until it is confirmed.
        Assert.NotEqual(mapping, (await PreviewAsync(home, await StartAsync(home, account, "06/02/2026,1.00,Shop,Suburb\n"))).Mapping);
        await ConfirmAsync(home, changed.Import);
        Assert.Equal(mapping, (await PreviewAsync(home, await StartAsync(home, account, "06/02/2026,1.00,Shop,Suburb\n"))).Mapping);
        // One it can't read is guessed afresh.
        Assert.Equal("yyyy-MM-dd", (await PreviewAsync(home, await StartAsync(home, account, "2026-02-06,1.00,Shop,Suburb\n"))).Mapping.DateFormat);
    }

    [Fact]
    public async Task A_file_whose_columns_cannot_be_guessed_waits_for_a_mapping()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var draft = await StartAsync(home, account, "what,is,this\nno,idea,either\n");

        var preview = await PreviewAsync(home, draft);
        Assert.Null(preview.Mapping);
        Assert.Empty(preview.Rows);
        Assert.Equal(["what", "no"], preview.Columns[0].Samples);
        await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft)).AssertRefusedAsync(StatusCode.FailedPrecondition);

        CsvFileMapping Mapping() => new() { DateColumn = 0, AmountColumn = 1, DescriptionColumn = 2, DateFormat = "dd/MM/yyyy" };
        var wrong = await home.PutAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/mapping", new SetCsvMappingRequest { Version = draft.Version, Mapping = Mapping() });
        Assert.Equal(2, wrong.Counts.Problems);

        var none = Mapping();
        none.ClearAmountColumn();
        var format = Mapping();
        format.DateFormat = "R";
        foreach (var mapping in new[] { none, format })
        {
            await home.PutRawAsync($"/prospera/v1/imports/{draft.Id}/mapping", new SetCsvMappingRequest { Version = wrong.Import.Version, Mapping = mapping }).AssertRefusedAsync(StatusCode.InvalidArgument);
        }
    }

    [Fact]
    public async Task Rules_run_over_the_rows_an_import_saves()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var category = await home.AddCategoryAsync();
        await home.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest { Text = "coffee", AccountId = account.Id, CategoryId = category.Id });

        var done = await ImportAsync(home, account, February);

        Assert.Equal(2, done.CategorisedCount);
        Assert.Equal(2, (await home.TransactionsAsync(account)).Count(t => t.CategoryId == category.Id && t.CategorisedByRule));
    }

    [Fact]
    public async Task Ofx_ids_are_the_identity_and_never_leave_the_server()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        static string Ofx(string name) => "OFXHEADER:100\n\n<OFX><BANKACCTFROM><ACCTID>1</BANKACCTFROM><BANKTRANLIST><STMTTRN><DTPOSTED>20260203<TRNAMT>-1.50<FITID>secret-id<NAME>"
            + name + "</STMTTRN></BANKTRANLIST></OFX>";
        await ImportAsync(home, account, Ofx("Pending shop"), "a.ofx");

        var preview = await PreviewAsync(home, await StartAsync(home, account, Ofx("Shop, settled"), "b.ofx"));

        Assert.Equal(ImportRowState.AlreadyImported, Assert.Single(preview.Rows).State);
        Assert.DoesNotContain("secret-id", preview.ToString(), StringComparison.Ordinal);
        Assert.Null(preview.Mapping);
        Assert.Empty(preview.Columns);
    }

    [Theory]
    [InlineData("picture.png", "\0PNG")]
    [InlineData("empty.csv", "")]
    [InlineData("broken.ofx", "<?xml version=\"1.0\"?><OFX>")]
    public async Task A_file_that_cannot_be_read_is_refused(string name, string text)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();

        Assert.Equal("content", Field(await home.PostRawAsync("/prospera/v1/imports", File(account, text, name)).AssertRefusedAsync(StatusCode.InvalidArgument)));
    }

    [Fact]
    public async Task The_largest_files_fit_and_larger_ones_say_so()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var text = new StringBuilder();
        for (var i = 0; i < 20_000; i++) text.Append("03/02/2026,-1.00,Row ").Append(i).Append(' ').Append('x', 220).Append('\n');
        Assert.InRange(text.Length, 4_500_000, 5 * 1024 * 1024);

        var done = await ImportAsync(home, account, text.ToString());
        Assert.Equal(20_000, done.Result.Saved);
        await UndoAsync(home, done);

        text.Append('y', 5 * 1024 * 1024 + 1 - text.Length);
        Assert.Equal("content", Field(await home.PostRawAsync("/prospera/v1/imports", File(account, text.ToString())).AssertRefusedAsync(StatusCode.InvalidArgument)));
    }

    [Fact]
    public async Task Rows_that_cannot_be_saved_are_problems()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();

        var draft = await StartAsync(home, account, Header + "03/02/2026,-1.00,Fine,\n03/02/2999,-1.00,Far off,\n03/02/2026,999999999999999.00,Huge,\n03/02/2026,-1.00," + new string('z', 900) + ",\n");
        var preview = await PreviewAsync(home, draft);

        Assert.Equal([ImportRowState.New, ImportRowState.Problem, ImportRowState.Problem, ImportRowState.New], preview.Rows.Select(r => r.State));
        await ConfirmAsync(home, draft);
        Assert.Equal(new ImportResult { AlreadyImported = 2, Problems = 2 }, (await ConfirmAsync(home, await StartAsync(home, account, Header
            + "03/02/2026,-1.00,Fine,\n03/02/2999,-1.00,Far off,\n03/02/2026,999999999999999.00,Huge,\n03/02/2026,-1.00," + new string('z', 900) + ",\n"))).Result);
    }

    [Fact]
    public async Task An_account_with_only_undone_imports_can_be_deleted()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await UndoAsync(home, await ImportAsync(home, account, February));

        await home.Client.CallAsync<DeleteAccountResponse>(HttpMethod.Delete, $"/prospera/v1/accounts/{account.Id}");
    }

    private const string OfxHead = "OFXHEADER:100 <OFX><BANKACCTFROM><ACCTID>1</BANKACCTFROM><BANKTRANLIST>";

    private static string OfxRow(string date, string amount, string id, string name) =>
        $"<STMTTRN><DTPOSTED>{date}<TRNAMT>{amount}<FITID>{id}<NAME>{name}</STMTTRN>";

    [Fact]
    public async Task Ticking_one_row_of_a_one_line_file_saves_only_that_row()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        await home.SpendAsync(account, Day(2026, 2, 3), -1_00, "Typed in");
        await home.SpendAsync(account, Day(2026, 2, 3), -2_00, "Typed in");
        var draft = await StartAsync(home, account, OfxHead + OfxRow("20260203", "-1.00", "a", "One") + OfxRow("20260203", "-2.00", "b", "Two") + "</BANKTRANLIST></OFX>", "a.ofx");
        var rows = (await PreviewAsync(home, draft)).Rows;
        Assert.All(rows, r => Assert.Equal(ImportRowState.PossibleDuplicate, r.State));

        var done = await ConfirmAsync(home, draft, null, rows[1].Line);

        Assert.Equal(new ImportResult { Saved = 1, DuplicatesLeftOut = 1 }, done.Result);
        Assert.Contains(await home.TransactionsAsync(account), t => t.Description == "Two");
    }

    [Fact]
    public async Task A_repeated_bank_id_loses_nothing_and_stays_stable()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var file = OfxHead + OfxRow("20260203", "-1.00", "x", "One") + OfxRow("20260204", "-2.00", "x", "Two") + OfxRow("20260204", "-2.00", "x", "Two") + "</BANKTRANLIST></OFX>";
        var draft = await StartAsync(home, account, file, "a.ofx");
        var preview = await PreviewAsync(home, draft);
        Assert.Contains("file", preview.Rows[2].SkippedReason, StringComparison.Ordinal);

        var first = await ConfirmAsync(home, draft);
        Assert.Equal(2, first.Result.Saved);
        var again = await StartAsync(home, account, file, "a.ofx");
        Assert.Contains("account", (await PreviewAsync(home, again)).Rows[0].SkippedReason, StringComparison.Ordinal);
        Assert.Equal(0, (await ConfirmAsync(home, again)).Result.Saved);
        // The second file found both, so they would stay unless told otherwise.
        await home.RemoveImportAsync(first, shared: true);
        Assert.Equal(2, (await ImportAsync(home, account, file, "a.ofx")).Result.Saved);
        Assert.Equal(-3_00, (await home.AccountAsync(account.Id)).BalanceCents);
    }

    [Fact]
    public async Task A_draft_cannot_be_confirmed_after_its_account_takes_values()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(AccountKind.Mortgage);
        request.Source = BalanceSource.Transactions;
        var account = await home.AddAsync(request);
        var draft = await StartAsync(home, account, February);
        var edit = Edit(account);
        edit.Source = BalanceSource.Values;
        await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);

        await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft)).AssertRefusedAsync(StatusCode.FailedPrecondition);

        Assert.Empty(await home.TransactionsAsync(account));
    }

    [Fact]
    public async Task Removing_leaves_the_opening_of_an_account_that_takes_values()
    {
        using var home = await CreateAsync(fixture);
        var request = home.NewAccount(AccountKind.Mortgage, 500);
        request.Source = BalanceSource.Transactions;
        var account = await home.AddAsync(request);
        // Saves no rows, only the opening balance, so the source can still change afterwards.
        var done = await ConfirmAsync(home, await StartAsync(home, account, "nonsense,1.00,Shop\n03/02/2999,1.00,Shop\n"), new OpeningBalance { Date = Day(2026, 1, 1) });
        Assert.True(done is { MovedOpening: true, Result.Saved: 0 });
        var edit = Edit(await home.AccountAsync(account.Id));
        edit.Source = BalanceSource.Values;
        await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);

        var opening = (await home.AccountAsync(account.Id)).OpeningDate;

        Assert.Equal(ImportState.Undone, (await UndoAsync(home, done)).State);
        Assert.Equal(opening, (await home.AccountAsync(account.Id)).OpeningDate);
    }

    [Fact]
    public async Task A_dropped_future_row_leaves_no_file_balance_to_compare()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 100_00);

        var preview = await PreviewAsync(home, await StartAsync(home, account, Header + "03/02/2026,-20.00,Corner store,80.00\n04/02/2999,-5.00,Coffee,75.00\n"));

        Assert.Equal(1, preview.Counts.Problems);
        Assert.Equal(80_00, preview.BalanceCheck.BalanceAfterCents);
        Assert.False(preview.BalanceCheck.HasFileBalanceCents);
        Assert.False(preview.BalanceCheck.HasDifferenceCents);
        Assert.Equal(100_00, preview.SuggestedOpening.BalanceCents); // still what came before the first row
    }

    [Fact]
    public async Task A_draft_is_unusable_after_24_hours_even_before_it_is_cleaned()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var draft = await StartAsync(home, account, February);
        var mapping = (await PreviewAsync(home, draft)).Mapping;
        await fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.Id == Guid.Parse(draft.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedAt, DateTimeOffset.UtcNow.AddHours(-24).AddSeconds(-1))));
        draft.Version = (await RowAsync(draft)).Version;

        await home.Client.CallRawAsync(HttpMethod.Get, $"/prospera/v1/imports/{draft.Id}/preview").AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PutRawAsync($"/prospera/v1/imports/{draft.Id}/mapping", new SetCsvMappingRequest { Version = draft.Version, Mapping = mapping }).AssertRefusedAsync(StatusCode.FailedPrecondition);
        await home.PostRawAsync($"/prospera/v1/imports/{draft.Id}:confirm", Confirm(draft)).AssertRefusedAsync(StatusCode.FailedPrecondition);
        Assert.Empty((await home.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={account.Id}")).Imports);
    }

    [Fact]
    public async Task Deleting_an_account_waits_for_its_imports_before_locking_it()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var draft = await StartAsync(home, account, February);
        var (accountId, importId) = (Guid.Parse(account.Id), Guid.Parse(draft.Id));

        // Takes the locks a confirm does, in its order, with the delete arriving in between.
        var deleting = await fixture.WithDatabaseAsync(async db =>
        {
            await using var confirming = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM imports WHERE id = {importId} FOR UPDATE");
            var delete = home.DeleteRawAsync($"/prospera/v1/accounts/{account.Id}");
            for (var i = 0; i < 100 && await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE NOT granted").SingleAsync() == 0; i++) await Task.Delay(50);
            Assert.False(delete.IsCompleted);
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM accounts WHERE id = {accountId} FOR UPDATE NOWAIT");
            await confirming.CommitAsync();
            return delete;
        });

        using var deleted = await deleting;
        Assert.True(deleted.IsSuccessStatusCode);
    }
}
