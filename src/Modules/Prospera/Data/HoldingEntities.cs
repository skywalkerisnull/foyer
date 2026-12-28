using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;

namespace Prospera.Server.Data;

/// <summary>Something with a code that can be held: a share, an exchange-traded fund or an unlisted fund. One row for the household.</summary>
public sealed class SecurityEntity
{
    public const int CodeMax = 20;
    public const int NameMax = 100;

    public Guid Id { get; set; }
    public SecurityExchange Exchange { get; set; }
    /// <summary>In capitals.</summary>
    public required string Code { get; set; }
    public required string Name { get; set; }
    public SecurityKind Kind { get; set; }
    /// <summary>When it was delisted or taken over; null while it trades. Its last price then stands for good.</summary>
    public DateOnly? NoLongerTradesFrom { get; set; }
    /// <summary>The report that brought it (<see cref="ShareReportEntity"/>); null once a person has changed it, and for one that was typed.</summary>
    public Guid? ShareReportId { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>A code that a security had before, so that it is still found by it.</summary>
public sealed class SecurityPastCodeEntity
{
    public Guid SecurityId { get; set; }
    public required string Code { get; set; }
    /// <summary>The day it was changed here.</summary>
    public DateOnly Until { get; set; }
}

/// <summary>New units for old, from the start of a date: 2 for 1 is a split, 1 for 10 a consolidation.</summary>
public sealed class SecuritySplitEntity
{
    public const int Most = 10_000;

    public Guid SecurityId { get; set; }
    public DateOnly Date { get; set; }
    public int NewUnits { get; set; }
    public int OldUnits { get; set; }
}

/// <summary>
/// One security's closing price on a date, as it was then: a later split doesn't change it. What the household itself paid or got is a
/// price too, but it is worked out from the entry instead of being kept here.
/// </summary>
public sealed class SecurityPriceEntity
{
    public Guid SecurityId { get; set; }
    public DateOnly Date { get; set; }
    public PriceSource Source { get; set; }
    /// <summary>Millionths of a dollar for one unit.</summary>
    public long PriceMicros { get; set; }
    /// <summary>The report that brought it (<see cref="ShareReportEntity"/>); null once a person has changed it, and for one that was typed.</summary>
    public Guid? ShareReportId { get; set; }
}

/// <summary>
/// One thing that happened to a holding, which is a security in a shares account. A holding isn't stored: it is what its entries add up to.
/// A write locks the account's row, then the security's.
/// </summary>
public sealed class HoldingEntryEntity
{
    public const int ReferenceMax = 50;

    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public Guid SecurityId { get; set; }
    public HoldingEntryKind Kind { get; set; }
    /// <summary>The day of the trade, not the day the money moved.</summary>
    public DateOnly Date { get; set; }
    public DateOnly? SettlesOn { get; set; }
    /// <summary>Hundred-millionths of a unit; the kind says which way they go. For a correction, how many the statement says there were.</summary>
    public long UnitsE8 { get; set; }
    /// <summary>What was paid in all, received in all, or paid out; for units that came another way, what they cost.</summary>
    public long AmountCents { get; set; }
    /// <summary>Within a buy's amount, and already taken off a sale's.</summary>
    public long BrokerageCents { get; set; }
    public CostBasis CostBasis { get; set; }
    // For tax, when the statement is to hand. Nothing here is worked out from them.
    public long? FrankingCreditCents { get; set; }
    public long? FrankedCents { get; set; }
    public long? UnfrankedCents { get; set; }
    public long? WithheldCents { get; set; }
    /// <summary>What a reinvestment plan kept for next time.</summary>
    public long? CarriedForwardCents { get; set; }
    /// <summary>The shares account that units went to; null when they left the household, and for every other kind.</summary>
    public Guid? OtherAccountId { get; set; }
    public string? Reference { get; set; }
    /// <summary>The report that brought it (<see cref="ShareReportEntity"/>); null once a person has changed it, and for one that was typed.</summary>
    public Guid? ShareReportId { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

internal sealed class SecurityConfiguration : IEntityTypeConfiguration<SecurityEntity>
{
    public void Configure(EntityTypeBuilder<SecurityEntity> e)
    {
        e.ToTable("securities");
        e.HasKey(s => s.Id);
        e.Property(s => s.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(s => s.Exchange).HasColumnName("exchange").HasConversion<string>().HasMaxLength(20);
        e.Property(s => s.Code).HasColumnName("code").HasMaxLength(SecurityEntity.CodeMax);
        e.Property(s => s.Name).HasColumnName("name").HasMaxLength(SecurityEntity.NameMax);
        e.Property(s => s.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(s => s.NoLongerTradesFrom).HasColumnName("no_longer_trades_from");
        e.Property(s => s.ShareReportId).HasColumnName("share_report_id");
        e.HasIndex(s => s.ShareReportId).HasFilter("share_report_id IS NOT NULL");
        e.HasOne<ShareReportEntity>().WithMany().HasForeignKey(s => s.ShareReportId).OnDelete(DeleteBehavior.SetNull);
        e.Property(s => s.Version).IsRowVersion();
        e.HasIndex(s => new { s.Exchange, s.Code }).IsUnique();
    }
}

internal sealed class SecurityPastCodeConfiguration : IEntityTypeConfiguration<SecurityPastCodeEntity>
{
    public void Configure(EntityTypeBuilder<SecurityPastCodeEntity> e)
    {
        e.ToTable("security_past_codes");
        e.HasKey(c => new { c.SecurityId, c.Code });
        e.Property(c => c.SecurityId).HasColumnName("security_id");
        e.Property(c => c.Code).HasColumnName("code").HasMaxLength(SecurityEntity.CodeMax);
        e.Property(c => c.Until).HasColumnName("until");
        e.HasOne<SecurityEntity>().WithMany().HasForeignKey(c => c.SecurityId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SecuritySplitConfiguration : IEntityTypeConfiguration<SecuritySplitEntity>
{
    public void Configure(EntityTypeBuilder<SecuritySplitEntity> e)
    {
        e.ToTable("security_splits", t => t.HasCheckConstraint("ck_security_splits_ratio", "new_units > 0 AND old_units > 0 AND new_units <> old_units"));
        e.HasKey(s => new { s.SecurityId, s.Date });
        e.Property(s => s.SecurityId).HasColumnName("security_id");
        e.Property(s => s.Date).HasColumnName("date");
        e.Property(s => s.NewUnits).HasColumnName("new_units");
        e.Property(s => s.OldUnits).HasColumnName("old_units");
        e.HasOne<SecurityEntity>().WithMany().HasForeignKey(s => s.SecurityId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SecurityPriceConfiguration : IEntityTypeConfiguration<SecurityPriceEntity>
{
    public void Configure(EntityTypeBuilder<SecurityPriceEntity> e)
    {
        e.ToTable("security_prices", t => t.HasCheckConstraint("ck_security_prices_not_negative", "price_micros >= 0"));
        // Also finds the latest price on or before a date.
        e.HasKey(p => new { p.SecurityId, p.Date, p.Source });
        e.Property(p => p.SecurityId).HasColumnName("security_id");
        e.Property(p => p.Date).HasColumnName("date");
        e.Property(p => p.Source).HasColumnName("source").HasConversion<string>().HasMaxLength(20);
        e.Property(p => p.PriceMicros).HasColumnName("price_micros");
        e.Property(p => p.ShareReportId).HasColumnName("share_report_id");
        e.HasIndex(p => p.ShareReportId).HasFilter("share_report_id IS NOT NULL");
        e.HasOne<ShareReportEntity>().WithMany().HasForeignKey(p => p.ShareReportId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne<SecurityEntity>().WithMany().HasForeignKey(p => p.SecurityId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class HoldingEntryConfiguration : IEntityTypeConfiguration<HoldingEntryEntity>
{
    public void Configure(EntityTypeBuilder<HoldingEntryEntity> e)
    {
        e.ToTable("holding_entries", t =>
        {
            t.HasCheckConstraint("ck_holding_entries_amounts", "amount_cents >= 0 AND brokerage_cents >= 0 AND units_e8 >= 0");
            t.HasCheckConstraint("ck_holding_entries_other_account", "other_account_id IS NULL OR (kind = 'TransferOut' AND other_account_id <> account_id)");
        });
        e.HasKey(h => h.Id);
        e.Property(h => h.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(h => h.AccountId).HasColumnName("account_id");
        e.Property(h => h.SecurityId).HasColumnName("security_id");
        e.Property(h => h.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(h => h.Date).HasColumnName("date");
        e.Property(h => h.SettlesOn).HasColumnName("settles_on");
        e.Property(h => h.UnitsE8).HasColumnName("units_e8");
        e.Property(h => h.AmountCents).HasColumnName("amount_cents");
        e.Property(h => h.BrokerageCents).HasColumnName("brokerage_cents");
        e.Property(h => h.CostBasis).HasColumnName("cost_basis").HasConversion<string>().HasMaxLength(20);
        e.Property(h => h.FrankingCreditCents).HasColumnName("franking_credit_cents");
        e.Property(h => h.FrankedCents).HasColumnName("franked_cents");
        e.Property(h => h.UnfrankedCents).HasColumnName("unfranked_cents");
        e.Property(h => h.WithheldCents).HasColumnName("withheld_cents");
        e.Property(h => h.CarriedForwardCents).HasColumnName("carried_forward_cents");
        e.Property(h => h.OtherAccountId).HasColumnName("other_account_id");
        e.Property(h => h.Reference).HasColumnName("reference").HasMaxLength(HoldingEntryEntity.ReferenceMax);
        e.Property(h => h.ShareReportId).HasColumnName("share_report_id");
        e.HasIndex(h => h.ShareReportId).HasFilter("share_report_id IS NOT NULL");
        e.HasOne<ShareReportEntity>().WithMany().HasForeignKey(h => h.ShareReportId).OnDelete(DeleteBehavior.SetNull);
        e.Property(h => h.Version).IsRowVersion();
        e.HasIndex(h => new { h.AccountId, h.SecurityId, h.Date });
        e.HasIndex(h => h.SecurityId);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(h => h.AccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(h => h.OtherAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<SecurityEntity>().WithMany().HasForeignKey(h => h.SecurityId).OnDelete(DeleteBehavior.Restrict);
    }
}
