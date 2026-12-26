using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// One part of a transaction split between categories. A split transaction has two or more, with its own sign, that total its
/// amount. They are written only with its account locked, like the transaction itself, and go when it goes.
/// </summary>
public sealed class TransactionSplitEntity
{
    public Guid TransactionId { get; set; }
    /// <summary>1 for the first.</summary>
    public int Part { get; set; }
    public long AmountCents { get; set; }
    public Guid CategoryId { get; set; }
    public string Note { get; set; } = "";
    /// <summary>The budget a person said this part is for; null when they haven't.</summary>
    public Guid? ForBudgetId { get; set; }
}

internal sealed class TransactionSplitConfiguration : IEntityTypeConfiguration<TransactionSplitEntity>
{
    public void Configure(EntityTypeBuilder<TransactionSplitEntity> e)
    {
        e.ToTable("transaction_splits", t => t.HasCheckConstraint("ck_transaction_splits_amount", "amount_cents <> 0"));
        e.HasKey(s => new { s.TransactionId, s.Part });
        e.Property(s => s.TransactionId).HasColumnName("transaction_id");
        e.Property(s => s.Part).HasColumnName("part").ValueGeneratedNever();
        e.Property(s => s.AmountCents).HasColumnName("amount_cents");
        e.Property(s => s.CategoryId).HasColumnName("category_id");
        e.Property(s => s.Note).HasColumnName("note").HasMaxLength(TransactionEntity.NoteMax);
        e.Property(s => s.ForBudgetId).HasColumnName("for_budget_id");
        e.HasOne<TransactionEntity>().WithMany().HasForeignKey(s => s.TransactionId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<CategoryEntity>().WithMany().HasForeignKey(s => s.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}
