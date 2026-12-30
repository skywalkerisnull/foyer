using System.Globalization;
using System.Text;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.Server.Imports;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>An import that is cut off once it is saved and before it is linked. The figures are invented.</summary>
public sealed class ImportLinkerTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private const long First = 91_00, Second = 92_00;

    private ProsperaFactory host = null!;
    private Household home = null!;
    private Account joint = null!, card = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>One card payment that a person linked, so that the next like it links by itself.</summary>
    public async ValueTask InitializeAsync()
    {
        host = fixture.OnNewDatabase();
        home = await CreateAsync(fixture, host);
        (joint, card) = (await home.AddAsync(home.NewJointAccount()), await home.AddAsync(AccountKind.CreditCard));
        await ImportAsync(joint, 1, -First, "Transfer to Visa 1234");
        await ImportAsync(card, 1, First, "Payment thank you 88");
        await home.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = (await OneAsync(joint, -First)).Id, InId = (await OneAsync(card, First)).Id });
        await ImportAsync(joint, 2, -Second, "Transfer to Visa 1234");
    }

    public async ValueTask DisposeAsync()
    {
        home.Dispose();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task One_that_was_cut_off_is_linked_by_the_next_round_as_it_would_have_been()
    {
        var id = await CutOffAsync();
        Assert.Empty((await OneAsync(card, Second)).TransferAccountId);

        await ImportLinker.RoundAsync(host.Services, Ct);

        var linked = await OneAsync(card, Second);
        Assert.Equal((joint.Id, TransferLinker.Prospera), (linked.TransferAccountId, linked.LinkedBy));
        var transfer = await fixture.WithDatabaseAsync(async db => (await db.Transactions.FindAsync([Guid.Parse(linked.Id)], Ct))!.TransferId!.Value.ToString(), host);
        Assert.Equal(home.Alex.DisplayName, Assert.Single(await home.ChangesAsync(transfer)).PersonName);
        Assert.False(await PendingAsync(id));
    }

    [Fact]
    public async Task A_round_again_changes_nothing_and_what_was_unlinked_since_stays_so()
    {
        await CutOffAsync();
        await ImportLinker.RoundAsync(host.Services, Ct);
        await home.PostAsync<Transaction>($"/prospera/v1/transactions/{(await OneAsync(card, Second)).Id}:unlinkTransfer", new UnlinkTransferRequest());
        var before = await ChangesAsync();

        await ImportLinker.RoundAsync(host.Services, Ct);

        Assert.Empty((await OneAsync(card, Second)).TransferAccountId);
        Assert.Equal(before, await ChangesAsync());
    }

    [Fact]
    public async Task Two_rounds_at_once_link_it_once()
    {
        await CutOffAsync();
        var before = await ChangesAsync();

        await Task.WhenAll(ImportLinker.RoundAsync(host.Services, Ct), ImportLinker.RoundAsync(host.Services, Ct));

        Assert.Equal(joint.Id, (await OneAsync(card, Second)).TransferAccountId);
        Assert.Equal(before + 1, await ChangesAsync());
    }

    [Fact]
    public async Task Cleared_and_put_back_it_is_linked_too()
    {
        const string address = "/prospera/v1/start-again";
        await CutOffAsync();
        var cleared = await home.PostAsync<StartAgainStatus>(address, new StartAgainRequest { RequestId = Guid.NewGuid().ToString(), Phrase = "clear everything" });
        await ImportLinker.RoundAsync(host.Services, Ct);
        await home.PostAsync<StartAgainStatus>($"{address}/{cleared.LatestId}:putBack", new PutBackRequest { RequestId = Guid.NewGuid().ToString(), LatestId = cleared.LatestId });

        await ImportLinker.RoundAsync(host.Services, Ct);

        Assert.Equal(joint.Id, (await OneAsync(card, Second)).TransferAccountId);
    }

    [Fact]
    public async Task One_removed_before_the_round_is_left_alone()
    {
        var id = await CutOffAsync();
        await home.RemoveImportAsync((await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{id}")).Import);
        var before = await ChangesAsync();

        await ImportLinker.RoundAsync(host.Services, Ct);

        Assert.Equal(before, await ChangesAsync());
    }

    /// <summary>A row that another file has too stays when the import is removed, and hasn't been linked either.</summary>
    [Fact]
    public async Task A_row_that_passes_to_another_import_waits_with_it()
    {
        var id = await CutOffAsync();
        await ImportAsync(card, 2, Second, "Payment thank you 88", ("13", -3_00, "Corner store"));
        await home.RemoveImportAsync((await home.GetAsync<GetImportResponse>($"/prospera/v1/imports/{id}")).Import);
        Assert.Empty((await OneAsync(card, Second)).TransferAccountId);

        await ImportLinker.RoundAsync(host.Services, Ct);

        Assert.Equal(joint.Id, (await OneAsync(card, Second)).TransferAccountId);
    }

    [Fact]
    public async Task One_that_keeps_failing_waits_longer_each_time_and_is_given_up_after_a_day()
    {
        var id = await CutOffAsync(mended: false);
        var waits = new List<double>();
        for (var i = 0; i < 20 && await DueAsync() is not null; i++)
        {
            await RunAsync("UPDATE prospera.imports SET link_due = now() - interval '1 second' WHERE link_due IS NOT NULL");
            await ImportLinker.RoundAsync(host.Services, Ct);
            if (await DueAsync() is { } next) waits.Add(Math.Round((next - DateTimeOffset.UtcNow).TotalMinutes));
            // Not before its time.
            var tries = await TriesAsync();
            await ImportLinker.RoundAsync(host.Services, Ct);
            Assert.Equal(tries, await TriesAsync());
        }

        Assert.Equal([10, 20, 40, 80, 160, 320, 640], waits);
        Assert.Equal(ImportLinker.TriesMost, await TriesAsync());

        Task<DateTimeOffset?> DueAsync() => fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.Id == Guid.Parse(id)).Select(i => i.LinkDue).SingleAsync(Ct), host);
        Task<short> TriesAsync() => fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.Id == Guid.Parse(id)).Select(i => i.LinkTries).SingleAsync(Ct), host);
    }

    [Fact]
    public async Task One_that_gave_up_waiting_is_tried_later_and_keeps_none_of_the_others_waiting()
    {
        // Two of those there are, as if they had been cut off as well.
        Assert.Equal(2, await RunAsync("UPDATE prospera.imports SET link_due = now() - interval '1 second' WHERE id IN (SELECT id FROM prospera.imports WHERE state = 'Confirmed' ORDER BY created_at, id LIMIT 2)"));

        // The round's own scope, the one for what is waiting, and then the first import's.
        await ImportLinker.RoundAsync(new GivesUp(host.Services, at: 3), Ct);

        var tries = await fixture.WithDatabaseAsync(db => db.Imports.OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).Take(2).Select(i => new { i.LinkTries, IsWaiting = i.LinkDue != null }).ToListAsync(Ct), host);
        Assert.Equal([(1, true), (0, false)], tries.Select(t => ((int)t.LinkTries, t.IsWaiting)));
    }

    /// <summary>The server's services, but for one scope that gives up waiting.</summary>
    private sealed class GivesUp(IServiceProvider services, int at) : IServiceProvider, IServiceScopeFactory
    {
        private int scopes;
        public object? GetService(Type serviceType) => serviceType == typeof(IServiceScopeFactory) ? this : services.GetService(serviceType);
        public IServiceScope CreateScope() => ++scopes == at ? throw new TaskCanceledException() : services.CreateScope();
    }

    /// <summary>What an import that saves something leaves, whether it links anything or not.</summary>
    [Fact]
    public async Task One_that_was_not_cut_off_leaves_nothing_to_do() =>
        Assert.False(await fixture.WithDatabaseAsync(db => db.Imports.AnyAsync(i => i.LinkDue != null, Ct), host));

    /// <summary>The import is saved, and then linking fails as the database refuses it. Returns the import's id.</summary>
    private async Task<string> CutOffAsync(bool mended = true)
    {
        await RunAsync("""
            CREATE FUNCTION public.cut_off() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''cut off''; END';
            CREATE TRIGGER cut_off BEFORE UPDATE OF transfer_id ON prospera.transactions FOR EACH ROW EXECUTE FUNCTION public.cut_off();
            """);
        var draft = await StartAsync(card, 2, Second, "Payment thank you 88");
        // Saved is saved, for the first and for one that is sent again.
        for (var i = 0; i < 2; i++)
        {
            var done = await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
            Assert.Equal((ImportState.Confirmed, 1, 0), (done.State, done.Result.Saved, done.LinkedCount));
        }

        if (mended) await RunAsync("DROP TRIGGER cut_off ON prospera.transactions; DROP FUNCTION public.cut_off()");
        return draft.Id;
    }

    private Task<int> RunAsync(string sql) => fixture.WithDatabaseAsync(db => db.Database.ExecuteSqlRawAsync(sql, Ct), host);

    private Task<bool> PendingAsync(string id) => fixture.WithDatabaseAsync(db => db.Imports.Where(i => i.Id == Guid.Parse(id)).Select(i => i.LinkDue != null).SingleAsync(Ct), host);

    private Task<int> ChangesAsync() => fixture.WithDatabaseAsync(db => db.Changes.CountAsync(Ct), host);

    private async Task<Transaction> OneAsync(Account account, long cents) => Assert.Single(await home.TransactionsAsync(account), t => t.AmountCents == cents);

    private async Task ImportAsync(Account account, int month, long cents, string description, params (string Day, long Cents, string Description)[] more)
    {
        var draft = await StartAsync(account, month, cents, description, more);
        await home.PostAsync<Import>($"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
    }

    private Task<Import> StartAsync(Account account, int month, long cents, string description, params (string Day, long Cents, string Description)[] more)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"Date,Amount,Description\n12/{month:00}/2026,{cents / 100m:0.00},{description}\n")
            + string.Concat(more.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Day}/{month:00}/2026,{m.Cents / 100m:0.00},{m.Description}\n")));
        return home.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "bank.csv", Content = ByteString.CopyFrom(text, Encoding.UTF8) });
    }
}
