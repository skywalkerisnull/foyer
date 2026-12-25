using Microsoft.EntityFrameworkCore;

namespace Prospera.Server.Data;

public sealed class ProsperaDbContext(DbContextOptions<ProsperaDbContext> options) : DbContext(options)
{
    public DbSet<PersonEntity> People => Set<PersonEntity>();

    /// <summary>Each entity's mapping is an <see cref="IEntityTypeConfiguration{TEntity}"/> beside it.</summary>
    protected override void OnModelCreating(ModelBuilder model) => model.ApplyConfigurationsFromAssembly(typeof(ProsperaDbContext).Assembly);
}
