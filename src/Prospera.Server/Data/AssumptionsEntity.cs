using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>What the forecast assumes. There is one row, and none while everything is at its default.</summary>
public sealed class AssumptionsEntity
{
    /// <summary>The id of the only row, also used in the change record.</summary>
    public static readonly Guid OnlyId = new("7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01");

    public Guid Id { get; set; } = OnlyId;

    // New ones are the defaults: the household's starting point, not predictions.
    public int Years { get; set; } = 5;
    public int InflationBp { get; set; } = 250;
    public int WageGrowthBp { get; set; } = 300;
    public int PropertyGrowthBp { get; set; } = 300;
    public int SharesGrowthBp { get; set; } = 600;
    public int SuperGrowthBp { get; set; } = 600;
    public int VehicleGrowthBp { get; set; } = -1500;
    public int SettlementMonth { get; set; } = 10;
    public int SettlementDay { get; set; } = 31;
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>What a person's tax estimate needs beyond their pay.</summary>
public sealed class PersonTaxEntity
{
    public Guid PersonId { get; set; }
    public long OtherDeductionsYearlyCents { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

internal sealed class AssumptionsConfiguration : IEntityTypeConfiguration<AssumptionsEntity>
{
    public void Configure(EntityTypeBuilder<AssumptionsEntity> e)
    {
        e.ToTable("assumptions", t => t.HasCheckConstraint("ck_assumptions_one_row", $"id = '{AssumptionsEntity.OnlyId}'"));
        e.HasKey(a => a.Id);
        e.Property(a => a.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(a => a.Years).HasColumnName("years");
        e.Property(a => a.InflationBp).HasColumnName("inflation_bp");
        e.Property(a => a.WageGrowthBp).HasColumnName("wage_growth_bp");
        e.Property(a => a.PropertyGrowthBp).HasColumnName("property_growth_bp");
        e.Property(a => a.SharesGrowthBp).HasColumnName("shares_growth_bp");
        e.Property(a => a.SuperGrowthBp).HasColumnName("super_growth_bp");
        e.Property(a => a.VehicleGrowthBp).HasColumnName("vehicle_growth_bp");
        e.Property(a => a.SettlementMonth).HasColumnName("settlement_month");
        e.Property(a => a.SettlementDay).HasColumnName("settlement_day");
        e.Property(a => a.Version).IsRowVersion();
    }
}

internal sealed class PersonTaxConfiguration : IEntityTypeConfiguration<PersonTaxEntity>
{
    public void Configure(EntityTypeBuilder<PersonTaxEntity> e)
    {
        e.ToTable("person_tax", t => t.HasCheckConstraint("ck_person_tax_deductions", "other_deductions_yearly_cents >= 0"));
        e.HasKey(p => p.PersonId);
        e.Property(p => p.PersonId).HasColumnName("person_id").ValueGeneratedNever();
        e.Property(p => p.OtherDeductionsYearlyCents).HasColumnName("other_deductions_yearly_cents");
        e.Property(p => p.Version).IsRowVersion();
        e.HasOne<PersonEntity>().WithOne().HasForeignKey<PersonTaxEntity>(p => p.PersonId).OnDelete(DeleteBehavior.Cascade);
    }
}
