using Microsoft.EntityFrameworkCore;

namespace Prospera.Server.Data;

public sealed class ProsperaDbContext(DbContextOptions<ProsperaDbContext> options) : DbContext(options)
{
    public DbSet<PersonEntity> People => Set<PersonEntity>();
    public DbSet<AccountEntity> Accounts => Set<AccountEntity>();
    public DbSet<RecordedValueEntity> RecordedValues => Set<RecordedValueEntity>();
    public DbSet<TransactionEntity> Transactions => Set<TransactionEntity>();
    public DbSet<TransactionSplitEntity> TransactionSplits => Set<TransactionSplitEntity>();
    public DbSet<CategoryEntity> Categories => Set<CategoryEntity>();
    public DbSet<CategoryRuleEntity> CategoryRules => Set<CategoryRuleEntity>();
    public DbSet<ImportEntity> Imports => Set<ImportEntity>();
    public DbSet<AccountCsvMappingEntity> AccountCsvMappings => Set<AccountCsvMappingEntity>();
    public DbSet<AccountTermsEntity> AccountTerms => Set<AccountTermsEntity>();
    public DbSet<AccountOffsetEntity> AccountOffsets => Set<AccountOffsetEntity>();
    public DbSet<PayDetailEntity> PayDetails => Set<PayDetailEntity>();
    public DbSet<RentalDetailEntity> RentalDetails => Set<RentalDetailEntity>();
    public DbSet<PersonTaxEntity> PersonTax => Set<PersonTaxEntity>();
    public DbSet<AssumptionsEntity> Assumptions => Set<AssumptionsEntity>();
    public DbSet<RecurringItemEntity> RecurringItems => Set<RecurringItemEntity>();
    public DbSet<RecurringExceptionEntity> RecurringExceptions => Set<RecurringExceptionEntity>();
    public DbSet<RecurringDismissalEntity> RecurringDismissals => Set<RecurringDismissalEntity>();
    public DbSet<ChangeEntity> Changes => Set<ChangeEntity>();

    /// <summary>Each entity's mapping is an <see cref="IEntityTypeConfiguration{TEntity}"/> beside it.</summary>
    protected override void OnModelCreating(ModelBuilder model) => model.ApplyConfigurationsFromAssembly(typeof(ProsperaDbContext).Assembly);
}
