using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>Upserts, many rows at once, held rows and turns, on PostgreSQL itself: what the parts use in place of SQL of their own.</summary>
public sealed class DatabaseWordsTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Sort { Plain, Odd }

    public sealed class Tick
    {
        public Guid Id { get; set; } = Guid.CreateVersion7();
        public required string Name { get; set; }
        public DateOnly On { get; set; }
        public Sort Sort { get; set; }
        public string? Note { get; set; }
        public string[] Words { get; set; } = [];
        public int Count { get; set; }
        public uint Version { get; set; }
        public List<Mark> Marks { get; set; } = [];
    }

    public sealed class Mark
    {
        public long Id { get; set; }
        public Guid TickId { get; set; }
    }

    private sealed class Ticks(string database) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseNpgsql(database).AddInterceptors(RowLockInterceptor.Instance);

        protected override void OnModelCreating(ModelBuilder model)
        {
            model.Entity<Tick>(e =>
            {
                e.ToTable("odd {ticks}", "kept");
                e.Property(t => t.On).HasColumnName("on");
                e.Property(t => t.Sort).HasConversion<string>();
                e.Property(t => t.Version).IsRowVersion();
                e.HasIndex(t => new { t.Name, t.On }).IsUnique();
                e.HasMany(t => t.Marks).WithOne().HasForeignKey(m => m.TickId);
            });
        }
    }

    private async Task<string> MadeAsync()
    {
        var database = await services.NewDatabaseAsync();
        await using var db = new Ticks(database);
        await db.Database.EnsureCreatedAsync(Ct);
        return database;
    }

    private static readonly DateOnly Day = new(2026, 12, 31);

    [Fact]
    public async Task One_that_is_there_is_changed_and_keeps_its_id_and_what_was_not_named()
    {
        await using var db = new Ticks(await MadeAsync());
        var first = new Tick { Name = "it's", On = Day, Sort = Sort.Odd, Note = null, Words = ["a", "b,c"], Count = 1 };
        Assert.Equal(1, await db.UpsertAsync(first, Ct, on: t => new { t.Name, t.On }));
        Assert.Equal(1, await db.UpsertAsync(new Tick { Name = "it's", On = Day, Sort = Sort.Plain, Note = "new", Count = 9 }, Ct, on: t => new { t.Name, t.On }, change: t => new { t.Note, t.Sort }));
        var kept = await db.Set<Tick>().SingleAsync(Ct);
        Assert.Equal((first.Id, Sort.Plain, "new", 1), (kept.Id, kept.Sort, kept.Note, kept.Count));
        Assert.Equal(["a", "b,c"], kept.Words);
        db.ChangeTracker.Clear();

        // By its key, everything else is changed when nothing is named.
        first.Count = 5;
        await db.UpsertAsync(first, Ct);
        kept = await db.Set<Tick>().SingleAsync(Ct);
        Assert.Equal((5, null, Sort.Odd), (kept.Count, kept.Note, kept.Sort));
    }

    [Fact]
    public async Task Only_those_missing_are_added_and_a_second_is_refused_when_none_may_be_there()
    {
        await using var db = new Ticks(await MadeAsync());
        Tick Of(string name) => new() { Name = name, On = Day };
        Assert.Equal(2, await db.InsertAllMissingAsync([Of("a"), Of("b")], Ct));
        Assert.Equal(1, await db.InsertAllMissingAsync([Of("b"), Of("c")], Ct));
        Assert.Equal(0, await db.InsertAllMissingAsync(Array.Empty<Tick>(), Ct));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => db.BulkInsertAsync([Of("d"), Of("a")], Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, refused.SqlState);
        Assert.Equal(["a", "b", "c"], await db.Set<Tick>().Select(t => t.Name).Order().ToListAsync(Ct));
    }

    [Fact]
    public async Task More_than_one_statement_holds_go_in_together_or_not_at_all()
    {
        await using var db = new Ticks(await MadeAsync());
        var many = Enumerable.Range(0, 20_000).Select(i => new Tick { Name = "n" + i, On = Day }).ToList();
        many.Add(new Tick { Name = "n0", On = Day });
        await Assert.ThrowsAsync<PostgresException>(() => db.BulkInsertAsync(many, Ct));
        Assert.Equal(0, await db.Set<Tick>().CountAsync(Ct));
        many.RemoveAt(many.Count - 1);
        Assert.Equal(20_000, await db.BulkInsertAsync(many, Ct));
        // Numbered by the database.
        Assert.Equal(2, await db.BulkInsertAsync([new Mark { TickId = many[0].Id }, new Mark { TickId = many[1].Id }], Ct));
        Assert.Equal(2, await db.Set<Mark>().Select(m => m.Id).Distinct().CountAsync(Ct));
    }

    [Fact]
    public async Task A_running_total_is_added_to_by_many_at_once_and_stops_at_its_limit()
    {
        var database = await MadeAsync();
        async Task<bool> OneMoreAsync()
        {
            await using var db = new Ticks(database);
            await db.InsertMissingAsync(new Tick { Name = "total", On = Day }, Ct);
            return await db.Set<Tick>().Where(t => t.Name == "total" && t.Count < 7).ExecuteUpdateAsync(s => s.SetProperty(t => t.Count, t => t.Count + 1), Ct) == 1;
        }

        var let = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => OneMoreAsync()));
        Assert.Equal(7, let.Count(x => x));
    }

    [Fact]
    public async Task A_held_row_is_waited_for_or_passed_over()
    {
        var database = await MadeAsync();
        await using var one = new Ticks(database);
        await one.BulkInsertAsync([new Tick { Name = "a", On = Day }, new Tick { Name = "b", On = Day }], Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => one.Set<Tick>().ForUpdate().ToListAsync(Ct));

        await using var held = await one.Database.BeginTransactionAsync(Ct);
        // With what hangs off it: only the row itself is held.
        var a = await one.Set<Tick>().Include(t => t.Marks).Where(t => t.Name == "a").OrderBy(t => t.Id).ForUpdate().ToListAsync(Ct);
        a[0].Count = 1;

        await using var two = new Ticks(database);
        await using var other = await two.Database.BeginTransactionAsync(Ct);
        Assert.Equal(["b"], await two.Set<Tick>().OrderBy(t => t.Name).ForUpdateSkippingHeld().Select(t => t.Name).ToListAsync(Ct));
        var waiting = two.Set<Tick>().Where(t => t.Name == "a").ForNoKeyUpdate().FirstAsync(Ct);
        await Task.Delay(300, Ct);
        Assert.False(waiting.IsCompleted);
        await one.SaveChangesAsync(Ct);
        await held.CommitAsync(Ct);
        Assert.Equal(1, (await waiting).Count);
    }

    [Fact]
    public async Task Sharing_is_beside_others_and_a_turn_is_alone()
    {
        using var home = CurrentHome.Be(Guid.NewGuid());
        var database = await MadeAsync();
        await using var one = new Ticks(database);
        await using var two = new Ticks(database);
        await using var three = new Ticks(database);
        await Assert.ThrowsAsync<InvalidOperationException>(() => one.TakeTurnAsync("t", Ct));
        await using var a = await one.Database.BeginTransactionAsync(Ct);
        await using var b = await two.Database.BeginTransactionAsync(Ct);
        await using var c = await three.Database.BeginTransactionAsync(Ct);
        await one.ShareTurnAsync("t", Ct);
        await two.ShareTurnAsync("t", Ct);
        await three.TakeTurnAsync("another", Ct);
        var alone = three.TakeTurnAsync("t", Ct);
        await a.CommitAsync(Ct);
        await Task.Delay(300, Ct);
        Assert.False(alone.IsCompleted);
        await b.CommitAsync(Ct);
        await alone;
    }

    [Fact]
    public async Task Two_homes_never_wait_for_each_others_turn_and_both_wait_for_the_installations()
    {
        var database = await MadeAsync();
        await using var one = new Ticks(database);
        await using var two = new Ticks(database);
        await using var a = await one.Database.BeginTransactionAsync(Ct);
        await using var b = await two.Database.BeginTransactionAsync(Ct);
        // Nobody's turn isn't everybody's.
        using (CurrentHome.None())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => one.TakeTurnAsync("t", Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => one.ShareTurnAsync("t", Ct));
            await one.TakeInstallationsTurnAsync("once", Ct);
        }

        using (CurrentHome.Be(Guid.NewGuid()))
        {
            await one.TakeTurnAsync("t", Ct);
            await one.TakeTurnAsync("u", Ct);
        }

        using (CurrentHome.Be(Guid.NewGuid()))
        {
            await two.WaitAtMostAsync(TimeSpan.FromSeconds(2), Ct);
            await two.TakeTurnAsync("t", Ct);
            await two.ShareTurnAsync("u", Ct);
            await two.WaitAtMostAsync(TimeSpan.FromMilliseconds(200), Ct);
            var over = await Record.ExceptionAsync(() => two.TakeInstallationsTurnAsync("once", Ct));
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(over).SqlState);
        }
    }

    [Fact]
    public async Task A_wait_has_an_end_and_it_was_that_transactions()
    {
        using var home = CurrentHome.Be(Guid.NewGuid());
        var database = await MadeAsync();
        await using var one = new Ticks(database);
        await using var two = new Ticks(database);
        await Assert.ThrowsAsync<InvalidOperationException>(() => one.WaitAtMostAsync(TimeSpan.FromSeconds(1), Ct));
        await using var a = await one.Database.BeginTransactionAsync(Ct);
        await one.TakeTurnAsync("t", Ct);
        await using (await two.Database.BeginTransactionAsync(Ct))
        {
            await two.WaitAtMostAsync(TimeSpan.FromMilliseconds(200), Ct);
            var over = await Record.ExceptionAsync(() => two.TakeTurnAsync("t", Ct));
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(over).SqlState);
        }

        await using var b = await two.Database.BeginTransactionAsync(Ct);
        var held = two.TakeTurnAsync("t", Ct);
        await Task.Delay(400, Ct);
        Assert.False(held.IsCompleted);
        await a.CommitAsync(Ct);
        await held;
    }
}
