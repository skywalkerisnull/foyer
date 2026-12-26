using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// An account's transactions checked against one bank statement: under way, or finished. It is written only with its
/// account locked (<see cref="AccountLocks"/>). A finished one's closing balance is the account's recorded value for its date.
/// </summary>
public sealed class ReconciliationEntity
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public DateOnly StatementDate { get; set; }
    /// <summary>The statement's closing balance while it is under way. A finished one goes by the recorded value.</summary>
    public long ClosingCents { get; set; }
    public bool IsFinished { get; set; }
    /// <summary>Counts every tick and edit, so that each one changes <see cref="Version"/>.</summary>
    public int Revision { get; set; }
    /// <summary>What was recorded for its date before finishing replaced it, to put back on undo; null when nothing was.</summary>
    public long? ValueBeforeCents { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>
/// A transaction ticked in a reconciliation; once that is finished, the transaction is reconciled. It goes when the
/// transaction does, which is how a finished statement comes to disagree.
/// </summary>
public sealed class ReconciliationTickEntity
{
    public Guid TransactionId { get; set; }
    public Guid ReconciliationId { get; set; }
}

internal sealed class ReconciliationConfiguration : IEntityTypeConfiguration<ReconciliationEntity>
{
    public void Configure(EntityTypeBuilder<ReconciliationEntity> e)
    {
        e.ToTable("reconciliations");
        e.HasKey(r => r.Id);
        e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(r => r.AccountId).HasColumnName("account_id");
        e.Property(r => r.StatementDate).HasColumnName("statement_date");
        e.Property(r => r.ClosingCents).HasColumnName("closing_cents");
        e.Property(r => r.IsFinished).HasColumnName("is_finished");
        e.Property(r => r.Revision).HasColumnName("revision");
        e.Property(r => r.ValueBeforeCents).HasColumnName("value_before_cents");
        e.Property(r => r.Version).IsRowVersion();
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(r => new { r.AccountId, r.StatementDate }).IsUnique();
        // One under way for each account.
        e.HasIndex(r => r.AccountId, "ix_reconciliations_open").IsUnique().HasFilter("NOT is_finished");
    }
}

internal sealed class ReconciliationTickConfiguration : IEntityTypeConfiguration<ReconciliationTickEntity>
{
    public void Configure(EntityTypeBuilder<ReconciliationTickEntity> e)
    {
        e.ToTable("reconciliation_ticks");
        e.HasKey(t => t.TransactionId);
        e.Property(t => t.TransactionId).HasColumnName("transaction_id");
        e.Property(t => t.ReconciliationId).HasColumnName("reconciliation_id");
        e.HasOne<TransactionEntity>().WithOne().HasForeignKey<ReconciliationTickEntity>(t => t.TransactionId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<ReconciliationEntity>().WithMany().HasForeignKey(t => t.ReconciliationId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(t => t.ReconciliationId);
    }
}
