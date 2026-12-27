using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>The salary behind a recurring income item.</summary>
public sealed class PayDetailEntity
{
    public Guid RecurringItemId { get; set; }
    public long GrossYearlyCents { get; set; }
    /// <summary>What arrives each pay, from a payslip; null when it isn't known.</summary>
    public long? NetPerPayCents { get; set; }
    public long SacrificePerPayCents { get; set; }
    public Guid? SuperAccountId { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

internal sealed class PayDetailConfiguration : IEntityTypeConfiguration<PayDetailEntity>
{
    public void Configure(EntityTypeBuilder<PayDetailEntity> e)
    {
        e.ToTable("pay_details", t => t.HasCheckConstraint("ck_pay_details_amounts", "gross_yearly_cents > 0 AND net_per_pay_cents >= 0 AND sacrifice_per_pay_cents >= 0"));
        e.HasKey(p => p.RecurringItemId);
        e.Property(p => p.RecurringItemId).HasColumnName("recurring_item_id").ValueGeneratedNever();
        e.HasOne<RecurringItemEntity>().WithOne().HasForeignKey<PayDetailEntity>(p => p.RecurringItemId).OnDelete(DeleteBehavior.Cascade);
        e.Property(p => p.GrossYearlyCents).HasColumnName("gross_yearly_cents");
        e.Property(p => p.NetPerPayCents).HasColumnName("net_per_pay_cents");
        e.Property(p => p.SacrificePerPayCents).HasColumnName("sacrifice_per_pay_cents");
        e.Property(p => p.SuperAccountId).HasColumnName("super_account_id");
        e.Property(p => p.Version).IsRowVersion();
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(p => p.SuperAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
