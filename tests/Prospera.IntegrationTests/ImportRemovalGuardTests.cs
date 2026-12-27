using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>Removing is the one thing about imports that deletes: what it takes to be let through, and what it does beside another write. The figures are invented.</summary>
[Collection(ProsperaCollection.Name)]
public class ImportRemovalGuardTests(ProsperaFixture fixture)
{
    private const string Header = "Date,Amount,Description\n";
    private const string First = Header + "03/02/2026,-20.00,Grocer\n04/02/2026,-12.00,Coffee\n";
    private const string Overlap = Header + "03/02/2026,-20.00,Grocer\n05/02/2026,-7.00,Bakery\n";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Import> StartAsync(Household home, Account account, string text, string name) => home.PostAsync<Import>(
        "/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = name, Content = Google.Protobuf.ByteString.CopyFromUtf8(text) });

    private static async Task<ConfirmImportRequest> SeenAsync(Household home, Account account, string text, string name, OpeningBalance? opening = null)
    {
        var draft = await StartAsync(home, account, text, name);
        var preview = await home.GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");
        return new() { Id = draft.Id, Version = preview.Import.Version, PlanToken = preview.PlanToken, NewOpening = opening };
    }

    private static async Task<Import> ImportAsync(Household home, Account account, string text, string name, OpeningBalance? opening = null)
    {
        var seen = await SeenAsync(home, account, text, name, opening);
        return await home.PostAsync<Import>($"/prospera/v1/imports/{seen.Id}:confirm", seen);
    }

    private static Task<HttpResponseMessage> RemoveAsync(Household home, Import import, UndoImportRequest request) =>
        home.PostRawAsync($"/prospera/v1/imports/{import.Id}:undo", request);

    private static Task<GetImportResponse> ReadAsync(Household home, Import import) => home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{import.Id}");

    private static OpeningBalance Opening(int day) => new() { Date = Day(2026, 1, day), BalanceCents = 0 };

    private static async Task<string[]> WhatAsync(Household home, Account account) =>
        [.. (await home.TransactionsAsync(account)).Select(t => t.Description).Order()];

    private static Task<Account> OpenedInFebruaryAsync(Household home)
    {
        var request = home.NewAccount();
        request.OpeningDate = Day(2026, 2, 1);
        return home.AddAsync(request);
    }

    [Fact]
    public async Task Nothing_is_removed_without_the_token_of_what_was_seen()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var done = await ImportAsync(home, account, First, "one.csv");

        await RemoveAsync(home, done, new()).AssertRefusedAsync(StatusCode.InvalidArgument);

        Assert.Equal(2, (await home.TransactionsAsync(account)).Count);
    }

    [Fact]
    public async Task A_token_for_keeping_shared_rows_does_not_remove_them_and_the_other_way_round()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var first = await ImportAsync(home, account, First, "one.csv");
        await ImportAsync(home, account, Overlap, "two.csv");
        var seen = await ReadAsync(home, first);

        await RemoveAsync(home, first, new() { PlanToken = seen.PlanToken, RemoveShared = true }).AssertRefusedAsync(StatusCode.Aborted);
        await RemoveAsync(home, first, new() { PlanToken = seen.RemovingAllPlanToken }).AssertRefusedAsync(StatusCode.Aborted);
        Assert.Equal(3, (await home.TransactionsAsync(account)).Count);

        await home.PostAsync<Import>($"/prospera/v1/imports/{first.Id}:undo", new UndoImportRequest { PlanToken = seen.RemovingAllPlanToken, RemoveShared = true });
        Assert.Equal(["Bakery"], await WhatAsync(home, account));
    }

    [Fact]
    public async Task The_page_removes_what_was_chosen_on_it()
    {
        using var home = await CreateAsync(fixture);
        using var browser = await fixture.PageClientAsync(ProsperaFixture.NewSubject());
        var account = await home.AddAsync();
        var first = await ImportAsync(home, account, First, "one.csv");
        await ImportAsync(home, account, Overlap, "two.csv");
        var page = await browser.ReadPageAsync($"/prospera/import/{first.Id}/undo");

        using var done = await browser.SendAsync(Pages.FormRequest(page, $"/prospera/import/{first.Id}/undo", ("shared", "remove")), Ct);

        Assert.Equal(["Bakery"], await WhatAsync(home, account));
    }

    [Fact]
    public async Task A_date_changed_since_where_a_tick_would_move_is_refused()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        // Added by another file as a different transaction, so it can take the tick of the first one's.
        var first = await ImportAsync(home, account, Header + "03/02/2026,-20.00,Grocer\n", "one.csv");
        var other = await SeenAsync(home, account, Header + "04/02/2026,-20.00,Grocer again\n", "two.csv");
        other.IncludeLines.Add(2);
        await home.PostAsync<Import>($"/prospera/v1/imports/{other.Id}:confirm", other);
        var open = await home.PostAsync<Reconciliation>($"/prospera/v1/accounts/{account.Id}/reconciliation", new StartReconciliationRequest { StatementDate = Day(2026, 2, 28), ClosingCents = -20_00 });
        var grocer = (await home.TransactionsAsync(account)).Single(t => t.Description == "Grocer");
        await home.PostAsync<TickTransactionsResponse>($"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, TransactionIds = { grocer.Id } });
        var seen = await ReadAsync(home, first);
        Assert.Equal(1, seen.Keeping.TicksMoved);

        // As a bank's later file might: the other copy is now too far from it.
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            var id = Guid.Parse(account.Id);
            await db.Database.ExecuteSqlAsync($"UPDATE transactions SET date = DATE '2026-02-20' WHERE account_id = {id} AND description = 'Grocer again'", Ct);
        }

        await RemoveAsync(home, first, new() { PlanToken = seen.PlanToken }).AssertRefusedAsync(StatusCode.Aborted);
    }

    /// <summary>
    /// Sends two writes while the account is held, the second once the first is waiting, then lets go. So the database takes them
    /// in that order.
    /// </summary>
    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> InOrderAsync(
        Account account, Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        Task<HttpResponseMessage> one, two;
        await using (var held = await db.Database.BeginTransactionAsync(Ct))
        {
            var id = Guid.Parse(account.Id);
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM accounts WHERE id = {id} FOR UPDATE", Ct);
            one = first();
            await WaitingAsync(1);
            two = second();
            await WaitingAsync(2);
            await held.RollbackAsync(Ct);
        }

        return (await one, await two);

        async Task WaitingAsync(int writers)
        {
            await using var watch = fixture.Factory.Services.CreateAsyncScope();
            var other = watch.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            for (var tries = 0; tries < 200; tries++)
            {
                var waiting = await other.Database.SqlQuery<int>(
                    $"""SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'""").SingleAsync(Ct);
                if (waiting >= writers) return;
                await Task.Delay(50, Ct);
            }

            Assert.Fail($"{writers} writes never came to be waiting.");
        }
    }

    public enum Beside { Tick, Split, Category, Confirm }

    [Theory]
    [InlineData(Beside.Tick, true)]
    [InlineData(Beside.Tick, false)]
    [InlineData(Beside.Split, true)]
    [InlineData(Beside.Split, false)]
    [InlineData(Beside.Category, true)]
    [InlineData(Beside.Category, false)]
    [InlineData(Beside.Confirm, true)]
    [InlineData(Beside.Confirm, false)]
    public async Task Beside_another_write_each_is_done_whole_or_refused(Beside beside, bool removalFirst)
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var done = await ImportAsync(home, account, First, "one.csv");
        var category = await home.AddCategoryAsync();
        var row = (await home.TransactionsAsync(account)).Single(t => t.Description == "Grocer");
        var open = await home.PostAsync<Reconciliation>($"/prospera/v1/accounts/{account.Id}/reconciliation", new StartReconciliationRequest { StatementDate = Day(2026, 2, 28), ClosingCents = -20_00 });
        // Overlaps what is being removed, so it was seen as already here.
        var confirm = await SeenAsync(home, account, Overlap, "two.csv");
        var removal = await home.RemovalAsync(done);
        Func<Task<HttpResponseMessage>> remove = () => RemoveAsync(home, done, removal);
        Func<Task<HttpResponseMessage>> write = beside switch
        {
            Beside.Tick => () => home.PostRawAsync($"/prospera/v1/reconciliations/{open.Id}:tick", new TickTransactionsRequest { Ticked = true, TransactionIds = { row.Id } }),
            Beside.Split => () => home.PostRawAsync($"/prospera/v1/transactions/{row.Id}:split", new SplitTransactionRequest
            {
                Version = row.Version,
                Parts = { new SplitPart { CategoryId = category.Id, AmountCents = -15_00 }, new SplitPart { CategoryId = category.Id, AmountCents = -5_00 } },
            }),
            Beside.Category => () => home.PostRawAsync("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { row.Id }, CategoryId = category.Id }),
            _ => () => home.PostRawAsync($"/prospera/v1/imports/{confirm.Id}:confirm", confirm),
        };

        var (one, two) = removalFirst ? await InOrderAsync(account, remove, write) : await InOrderAsync(account, write, remove);

        var (removed, wrote) = removalFirst ? (one, two) : (two, one);
        var left = await WhatAsync(home, account);
        if (removalFirst)
        {
            Assert.True(removed.IsSuccessStatusCode);
            Assert.InRange((int)wrote.StatusCode, 400, 499);
            Assert.Empty(left);
        }
        else
        {
            Assert.True(wrote.IsSuccessStatusCode);
            await Task.FromResult(removed).AssertRefusedAsync(StatusCode.Aborted);
            Assert.Equal(beside == Beside.Confirm ? ["Bakery", "Coffee", "Grocer"] : ["Coffee", "Grocer"], left);
        }
    }

    [Fact]
    public async Task Removing_one_import_twice_at_once_does_it_once()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync();
        var done = await ImportAsync(home, account, First, "one.csv");
        var removal = await home.RemovalAsync(done);

        var (one, two) = await InOrderAsync(account, () => RemoveAsync(home, done, removal), () => RemoveAsync(home, done, removal));

        Assert.True(one.IsSuccessStatusCode && two.IsSuccessStatusCode);
        Assert.Empty(await home.TransactionsAsync(account));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Of_two_imports_removed_at_once_the_later_is_refused_even_when_one_passes_to_the_other(bool moverFirst)
    {
        using var home = await CreateAsync(fixture);
        var account = await OpenedInFebruaryAsync(home);
        var mover = await ImportAsync(home, account, Header + "20/01/2026,-1.00,Old\n", "mover.csv", Opening(1));
        var heir = await ImportAsync(home, account, Header + "21/01/2026,-2.00,Older\n", "heir.csv");
        var (moving, held) = (await home.RemovalAsync(mover), await home.RemovalAsync(heir));
        Func<Task<HttpResponseMessage>> one = () => RemoveAsync(home, mover, moving), two = () => RemoveAsync(home, heir, held);

        var (first, second) = moverFirst ? await InOrderAsync(account, one, two) : await InOrderAsync(account, two, one);

        Assert.True(first.IsSuccessStatusCode);
        await Task.FromResult(second).AssertRefusedAsync(StatusCode.Aborted);
        Assert.Equal([moverFirst ? "Older" : "Old"], await WhatAsync(home, account));
    }

    [Fact]
    public async Task An_opening_passes_down_every_import_that_holds_something_and_goes_back_with_the_last()
    {
        using var home = await CreateAsync(fixture);
        var account = await OpenedInFebruaryAsync(home);
        var mover = await ImportAsync(home, account, Header + "20/01/2026,-1.00,A\n", "mover.csv", Opening(1));
        // Neither moved the opening, and both hold something dated before the old one.
        var second = await ImportAsync(home, account, Header + "21/01/2026,-2.00,B\n", "second.csv");
        var third = await ImportAsync(home, account, Header + "22/01/2026,-3.00,C\n", "third.csv");

        Assert.Equal("third.csv", (await ReadAsync(home, mover)).Keeping.OpeningPassedTo);
        await home.RemoveImportAsync(mover);
        Assert.Equal("second.csv", (await ReadAsync(home, third)).Keeping.OpeningPassedTo);
        await home.RemoveImportAsync(third);
        Assert.Equal(Day(2026, 1, 1), (await home.AccountAsync(account.Id)).OpeningDate);
        Assert.True((await ReadAsync(home, second)).Keeping.OpeningRestored);
        await home.RemoveImportAsync(second);

        Assert.Equal(Day(2026, 2, 1), (await home.AccountAsync(account.Id)).OpeningDate);
    }

    [Fact]
    public async Task An_import_that_moved_it_again_is_the_heir_over_one_that_moved_nothing()
    {
        using var home = await CreateAsync(fixture);
        var account = await OpenedInFebruaryAsync(home);
        var mover = await ImportAsync(home, account, Header + "20/01/2026,-1.00,A\n", "mover.csv", Opening(10));
        var again = await ImportAsync(home, account, Header + "05/01/2026,-2.00,B\n", "again.csv", Opening(1));
        await ImportAsync(home, account, Header + "22/01/2026,-3.00,C\n", "plain.csv");

        Assert.Equal("again.csv", (await ReadAsync(home, mover)).Keeping.OpeningPassedTo);
        await home.RemoveImportAsync(mover);
        // It now goes all the way back, once nothing is dated before there.
        Assert.Equal("plain.csv", (await ReadAsync(home, again)).Keeping.OpeningPassedTo);
    }
}
