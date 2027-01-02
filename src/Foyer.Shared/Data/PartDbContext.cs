using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Foyer;

/// <summary>
/// What every part's context is, Foyer's own too: it keeps homes apart (ADR-0028, section 3), and a part can't leave that out. Each table is a home's unless it's said otherwise here: it has the home's column,
/// shows only the rows of the home that's asking, gives a new row that home, and refuses to save another's. A part has nothing to do for it.
/// </summary>
/// <remarks>It's the first of two layers: SQL by hand isn't narrowed by it. The database's policies are the second, and the one that nothing gets round.</remarks>
public abstract class PartDbContext(DbContextOptions options) : DbContext(options)
{
    /// <summary>
    /// The tables that aren't any home's, each with why: read before a home is known, or the same for all of them. Whoever asks sees every row. <c>Whose.Installations</c> in the tests says the same.
    /// </summary>
    public virtual IReadOnlyDictionary<Type, string> Installations { get; } = new Dictionary<Type, string>();

    /// <summary>
    /// A home's table that hasn't the column yet. Only until step 6 of docs/design/homes-apart.md is done, and then this goes; <c>Whose.NotYet</c> in the tests says the same. A new table is made with the home
    /// (<see cref="KeepApart.KeepNewTablesApart"/>).
    /// </summary>
    public virtual bool HasNoHomeYet(Type row) => false;

    /// <summary>The home that's asking. On the context, as EF Core keeps the filter for every context there is but reads this for each question.</summary>
    internal Guid? HomeAsking
    {
        get
        {
            // It finds nothing, and that's somebody's empty page: said here too, as no policy holds whoever owns the tables.
            if (CurrentHome.IdOrNone is null) HomePolicies.AskedForNoHome(this.GetService<ILoggerFactory>().CreateLogger("Foyer.HomePolicies"), GetType().Name);
            return CurrentHome.IdOrNone;
        }
    }

    /// <summary>The part's own tables, as <c>OnModelCreating</c> would have them. The home is added to them after it.</summary>
    protected abstract void OnPartModelCreating(ModelBuilder model);

    protected sealed override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        OnPartModelCreating(modelBuilder);
        HomesApart.Keep(modelBuilder, this);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        OnlyTheHomes();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        OnlyTheHomes();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Refuses a row of another home, be it new, changed or deleted: it was read, or made, while this was for somebody else.</summary>
    private void OnlyTheHomes()
    {
        foreach (var entry in ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && e.Metadata.GetRootType().IsKeptApart()))
        {
            var (home, whose) = (CurrentHome.Id, entry.Property(HomesApart.Property));
            if (!Equals(whose.CurrentValue, home) || (entry.State != EntityState.Added && !Equals(whose.OriginalValue, home)))
                throw new InvalidOperationException($"This {entry.Metadata.ClrType.Name} is another home's, so nothing was saved.");
        }
    }
}
