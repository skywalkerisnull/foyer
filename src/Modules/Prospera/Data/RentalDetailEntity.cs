using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>What a rented-out property earns and costs. A write first locks the property's row (<see cref="AccountLocks"/>).</summary>
public sealed class RentalDetailEntity
{
    public Guid PropertyAccountId { get; set; }
    /// <summary>The loan whose interest is a cost of the rental. It belongs to one rental.</summary>
    public Guid? LoanAccountId { get; set; }
    /// <summary>Capital works and depreciation claimed for a year.</summary>
    public long CapitalWorksYearlyCents { get; set; }
    /// <summary>When false, a loss from 1 July 2027 is carried forward to later rent.</summary>
    public bool LossesReduceOtherIncome { get; set; }
    /// <summary>The recurring items that are its rent and costs.</summary>
    public List<RentalFlowEntity> Flows { get; set; } = [];
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>A recurring item that is a property's rent or one of its costs. It belongs to one property.</summary>
public sealed class RentalFlowEntity
{
    public Guid RecurringItemId { get; set; }
    public Guid PropertyAccountId { get; set; }
}

internal sealed class RentalDetailConfiguration : IEntityTypeConfiguration<RentalDetailEntity>
{
    public void Configure(EntityTypeBuilder<RentalDetailEntity> e)
    {
        e.ToTable("rental_details", t => t.HasCheckConstraint("ck_rental_details_capital_works", "capital_works_yearly_cents >= 0"));
        e.HasKey(r => r.PropertyAccountId);
        e.Property(r => r.PropertyAccountId).HasColumnName("property_account_id").ValueGeneratedNever();
        e.Property(r => r.LoanAccountId).HasColumnName("loan_account_id");
        e.Property(r => r.CapitalWorksYearlyCents).HasColumnName("capital_works_yearly_cents");
        e.Property(r => r.LossesReduceOtherIncome).HasColumnName("losses_reduce_other_income");
        e.Property(r => r.Version).IsRowVersion();
        // One rental each: its interest can only be claimed once.
        e.HasIndex(r => r.LoanAccountId).IsUnique();
        e.HasOne<AccountEntity>().WithOne().HasForeignKey<RentalDetailEntity>(r => r.PropertyAccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(r => r.LoanAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(r => r.Flows).WithOne().HasForeignKey(f => f.PropertyAccountId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RentalFlowConfiguration : IEntityTypeConfiguration<RentalFlowEntity>
{
    public void Configure(EntityTypeBuilder<RentalFlowEntity> e)
    {
        e.ToTable("rental_flows");
        e.HasKey(f => f.RecurringItemId);
        e.Property(f => f.RecurringItemId).HasColumnName("recurring_item_id").ValueGeneratedNever();
        e.HasOne<RecurringItemEntity>().WithOne().HasForeignKey<RentalFlowEntity>(f => f.RecurringItemId).OnDelete(DeleteBehavior.Cascade);
        e.Property(f => f.PropertyAccountId).HasColumnName("property_account_id");
    }
}
