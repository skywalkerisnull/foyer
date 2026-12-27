using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>A suggestion that someone said isn't recurring. It isn't made again for that account and description.</summary>
public sealed class RecurringDismissalEntity
{
    /// <summary>A transaction's text, after what says a transfer and its other account.</summary>
    public const int KeyMax = TransactionEntity.DescriptionMax + 50;

    public Guid AccountId { get; set; }
    /// <summary>What <see cref="Recurring.RecurringDetector"/> grouped its transactions by.</summary>
    public required string Key { get; set; }
}

internal sealed class RecurringDismissalConfiguration : IEntityTypeConfiguration<RecurringDismissalEntity>
{
    public void Configure(EntityTypeBuilder<RecurringDismissalEntity> e)
    {
        e.ToTable("recurring_dismissals");
        e.HasKey(d => new { d.AccountId, d.Key });
        e.Property(d => d.AccountId).HasColumnName("account_id");
        e.Property(d => d.Key).HasColumnName("key").HasMaxLength(RecurringDismissalEntity.KeyMax);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}
