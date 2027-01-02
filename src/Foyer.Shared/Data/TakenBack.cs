using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer;

/// <summary>Something people were told of that a change says is over, waiting to be taken off their lists: no longer than a moment, unless the container stopped just then.</summary>
public sealed class TakenBackEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The home it was told in.</summary>
    public required Guid HouseholdId { get; set; }
    public required string Part { get; set; }
    public required string About { get; set; }
    public string? Occasion { get; set; }
    /// <summary>What's told after this is told again, and stays.</summary>
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Taking back what people were told (<see cref="Notice.About"/>), in the same transaction as the change that makes it so: <c>await db.TakeBackAsync("mise", about, ct)</c> before it's committed. Once it is,
/// <see cref="TakenBackInterceptor"/> has it withdrawn at once, so the next page is right; what a stop leaves is found by the loop. A change that's given up takes nothing back.
/// </summary>
public static class TakenBack
{
    /// <summary>The one table, in Foyer's own schema. A part maps it to write there, and never makes or changes it.</summary>
    public static void HasTakenBack(this ModelBuilder model, bool owned = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.Entity<TakenBackEntity>(e =>
        {
            if (owned) e.ToTable("taken_back", "home");
            else e.ToTable("taken_back", "home", t => t.ExcludeFromMigrations());
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(t => t.HouseholdId).HasColumnName("household_id");
            e.Property(t => t.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(t => t.About).HasColumnName("about").HasMaxLength(Notice.LongestAbout);
            e.Property(t => t.Occasion).HasColumnName("occasion").HasMaxLength(Notice.LongestAbout);
            e.Property(t => t.At).HasColumnName("at");
            e.HasIndex(t => new { t.HouseholdId, t.Part });
        });
    }

    /// <summary>Saved with the change, by the SaveChanges that follows.</summary>
    /// <param name="db">The part's.</param>
    /// <param name="part">Whose notice it is.</param>
    /// <param name="about">As it was told.</param>
    /// <param name="occasion">Every one, unless it's said which.</param>
    public static void TakeBack(this DbContext db, string part, string about, string? occasion = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.Set<TakenBackEntity>().Add(new() { HouseholdId = CurrentHome.Id, Part = part, About = about, Occasion = occasion });
    }

    /// <summary>The same, saved here: for a change in a transaction, before it's committed.</summary>
    public static Task TakeBackAsync(this DbContext db, string part, string about, CancellationToken ct) => db.TakeBackAsync(part, [about], ct);

    public static async Task TakeBackAsync(this DbContext db, string part, IEnumerable<string> abouts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(abouts);
        foreach (var about in abouts) db.TakeBack(part, about);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A change written at once, which has no SaveChanges of its own, and what it takes back: both or neither.</summary>
    public static async Task TakingBackAsync(this DbContext db, string part, IEnumerable<string> abouts, Func<Task> change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(change);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await change();
        await db.TakeBackAsync(part, abouts, ct);
        await transaction.CommitAsync(ct);
    }
}

/// <summary>Has what was taken back withdrawn as soon as it's saved. One for each context, as it's told of that one's changes.</summary>
internal sealed class TakenBackInterceptor(IServiceProvider services) : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    public ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        foreach (var row in Of(eventData.Context, EntityState.Added)) row.At = services.GetRequiredService<TimeProvider>().GetUtcNow();
        return new(result);
    }

    public async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context?.Database.CurrentTransaction is null) await WithdrawAsync(eventData.Context);
        return result;
    }

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) => WithdrawAsync(eventData.Context);

    /// <summary>What an earlier one gave up wasn't saved.</summary>
    public ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context, Of(eventData.Context, EntityState.Unchanged));
        return new(result);
    }

    private async Task WithdrawAsync(DbContext? db)
    {
        var saved = Of(db, EntityState.Unchanged);
        if (saved.Count == 0) return;
        Forget(db, saved);
        // The change is saved, so whoever asked for it leaving doesn't stop this.
        // With a context of its own: this one still has the transaction that was just committed, and would ask in it.
        await using var scope = services.CreateAsyncScope();
        foreach (var part in saved.GroupBy(t => t.Part)) await scope.ServiceProvider.GetRequiredService<INotifier>().TakenBackAsync(part.Key, [.. part.Select(t => t.Id)], CancellationToken.None);
    }

    /// <summary>Without looking through everything else that's tracked for changes.</summary>
    private static List<TakenBackEntity> Of(DbContext? db, EntityState state)
    {
        if (db is null) return [];
        var looks = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            return [.. db.ChangeTracker.Entries<TakenBackEntity>().Where(e => e.State == state).Select(e => e.Entity)];
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = looks;
        }
    }

    private static void Forget(DbContext? db, IEnumerable<TakenBackEntity> rows)
    {
        foreach (var row in rows) db!.Entry(row).State = EntityState.Detached;
    }
}
