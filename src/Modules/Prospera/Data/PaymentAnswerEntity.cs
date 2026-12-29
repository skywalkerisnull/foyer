using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>What a person said of whether a payment will happen again. No row is no answer.</summary>
public enum PaymentSaid
{
    /// <summary>No forecast repeats it.</summary>
    OneOff,
    /// <summary>A forecast that would leave it out counts it for as often as ones like it came.</summary>
    Again,
}

/// <summary>
/// An answer about one transaction, which goes when that goes. One about a transfer is on each of its transactions, so it stays with either when they are unlinked or the other is removed. Written only
/// with their accounts locked.
/// </summary>
public sealed class PaymentAnswerEntity
{
    public Guid TransactionId { get; set; }
    public PaymentSaid Answer { get; set; }
    /// <summary>PostgreSQL's xmin: an answer from a page that showed another is refused.</summary>
    public uint Version { get; set; }
}

internal sealed class PaymentAnswerConfiguration : IEntityTypeConfiguration<PaymentAnswerEntity>
{
    public void Configure(EntityTypeBuilder<PaymentAnswerEntity> e)
    {
        e.ToTable("payment_answers", t => t.HasCheckConstraint("ck_payment_answers_answer", "answer IN ('OneOff', 'Again')"));
        e.HasKey(a => a.TransactionId);
        e.Property(a => a.TransactionId).HasColumnName("transaction_id").ValueGeneratedNever();
        e.Property(a => a.Answer).HasColumnName("answer").HasConversion<string>().HasMaxLength(20);
        e.Property(a => a.Version).IsRowVersion();
        e.HasOne<TransactionEntity>().WithOne().HasForeignKey<PaymentAnswerEntity>(a => a.TransactionId).OnDelete(DeleteBehavior.Cascade);
    }
}
