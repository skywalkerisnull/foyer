using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;

namespace Prospera.Server.Data;

/// <summary>Which of the terms an account's kind takes.</summary>
public enum TermsKind
{
    Loan,
    Savings,
    Card,
    Growth,
}

/// <summary>
/// What the forecast needs to know about one account: only the columns for its <see cref="Kind"/> are set. They stop counting
/// when the account becomes something that takes other terms. A write first locks the account's row
/// (<see cref="AccountLocks"/>).
/// </summary>
public sealed class AccountTermsEntity
{
    public Guid AccountId { get; set; }
    public TermsKind Kind { get; set; }

    /// <summary>For a loan or a savings account, one or more; the earliest also applies to every day before it.</summary>
    public List<AccountRateStepEntity> RateSteps { get; set; } = [];

    /// <summary>The account a loan or card is paid from.</summary>
    public Guid? PaidFromAccountId { get; set; }

    // A loan's.
    public RepaymentType? RepaymentType { get; set; }
    /// <summary>Null on an interest-only loan means until its term ends.</summary>
    public DateOnly? InterestOnlyUntil { get; set; }
    public DateOnly? TermEnds { get; set; }
    public Frequency? RepaymentFrequency { get; set; }
    public DateOnly? FirstRepayment { get; set; }
    /// <summary>What the household chooses to repay each time; the minimum is repaid when this is less.</summary>
    public long? SetRepaymentCents { get; set; }
    public int? ChargeDay { get; set; }
    public DateOnly? FixedUntil { get; set; }
    public List<AccountOffsetEntity> Offsets { get; set; } = [];

    // A savings account's.
    public int? BonusBp { get; set; }
    public BonusRule? BonusRule { get; set; }

    // A card's.
    public int? CardRateBp { get; set; }
    public int? StatementDay { get; set; }
    public int? DueDay { get; set; }
    public bool? PaidInFull { get; set; }
    /// <summary>What is paid each month when the card isn't paid in full.</summary>
    public long? SetPaymentCents { get; set; }

    // Anything valued.
    public int? YearlyRateBp { get; set; }
    public int? IncomeYieldBp { get; set; }
    /// <summary>Where shares pay their income; null when it is reinvested.</summary>
    public Guid? IncomePaidToAccountId { get; set; }

    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>A loan's or savings account's yearly rate from a date.</summary>
public sealed class AccountRateStepEntity
{
    public const int MaxBp = 5000;

    public Guid AccountId { get; set; }
    public DateOnly From { get; set; }
    public int RateBp { get; set; }
}

/// <summary>An offset account whose balance reduces a loan's interest. It belongs to one loan.</summary>
public sealed class AccountOffsetEntity
{
    public Guid LoanId { get; set; }
    public Guid OffsetId { get; set; }
}

internal sealed class AccountTermsConfiguration : IEntityTypeConfiguration<AccountTermsEntity>
{
    public void Configure(EntityTypeBuilder<AccountTermsEntity> e)
    {
        e.ToTable("account_terms", t =>
        {
            t.HasCheckConstraint("ck_account_terms_loan", "kind <> 'Loan' OR num_nulls(paid_from_account_id, repayment_type, term_ends, repayment_frequency, first_repayment, set_repayment_cents, charge_day) = 0");
            t.HasCheckConstraint("ck_account_terms_savings", "kind <> 'Savings' OR num_nulls(bonus_bp, bonus_rule) = 0");
            t.HasCheckConstraint("ck_account_terms_card", "kind <> 'Card' OR num_nulls(paid_from_account_id, card_rate_bp, statement_day, due_day, paid_in_full, set_payment_cents) = 0");
            t.HasCheckConstraint("ck_account_terms_growth", "kind <> 'Growth' OR num_nulls(yearly_rate_bp, income_yield_bp) = 0");
        });
        e.HasKey(t => t.AccountId);
        e.Property(t => t.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        e.Property(t => t.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(t => t.PaidFromAccountId).HasColumnName("paid_from_account_id");
        e.Property(t => t.RepaymentType).HasColumnName("repayment_type").HasConversion<string>().HasMaxLength(30);
        e.Property(t => t.InterestOnlyUntil).HasColumnName("interest_only_until");
        e.Property(t => t.TermEnds).HasColumnName("term_ends");
        e.Property(t => t.RepaymentFrequency).HasColumnName("repayment_frequency").HasConversion<string>().HasMaxLength(20);
        e.Property(t => t.FirstRepayment).HasColumnName("first_repayment");
        e.Property(t => t.SetRepaymentCents).HasColumnName("set_repayment_cents");
        e.Property(t => t.ChargeDay).HasColumnName("charge_day");
        e.Property(t => t.FixedUntil).HasColumnName("fixed_until");
        e.Property(t => t.BonusBp).HasColumnName("bonus_bp");
        e.Property(t => t.BonusRule).HasColumnName("bonus_rule").HasConversion<string>().HasMaxLength(20);
        e.Property(t => t.CardRateBp).HasColumnName("card_rate_bp");
        e.Property(t => t.StatementDay).HasColumnName("statement_day");
        e.Property(t => t.DueDay).HasColumnName("due_day");
        e.Property(t => t.PaidInFull).HasColumnName("paid_in_full");
        e.Property(t => t.SetPaymentCents).HasColumnName("set_payment_cents");
        e.Property(t => t.YearlyRateBp).HasColumnName("yearly_rate_bp");
        e.Property(t => t.IncomeYieldBp).HasColumnName("income_yield_bp");
        e.Property(t => t.IncomePaidToAccountId).HasColumnName("income_paid_to_account_id");
        e.Property(t => t.Version).IsRowVersion();
        e.HasOne<AccountEntity>().WithOne().HasForeignKey<AccountTermsEntity>(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(t => t.PaidFromAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(t => t.IncomePaidToAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(t => t.RateSteps).WithOne().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(t => t.Offsets).WithOne().HasForeignKey(o => o.LoanId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AccountRateStepConfiguration : IEntityTypeConfiguration<AccountRateStepEntity>
{
    public void Configure(EntityTypeBuilder<AccountRateStepEntity> e)
    {
        e.ToTable("account_rate_steps", t => t.HasCheckConstraint("ck_account_rate_steps_rate", "rate_bp BETWEEN 0 AND 5000"));
        e.HasKey(s => new { s.AccountId, s.From });
        e.Property(s => s.AccountId).HasColumnName("account_id");
        e.Property(s => s.From).HasColumnName("from_date");
        e.Property(s => s.RateBp).HasColumnName("rate_bp");
    }
}

internal sealed class AccountOffsetConfiguration : IEntityTypeConfiguration<AccountOffsetEntity>
{
    public void Configure(EntityTypeBuilder<AccountOffsetEntity> e)
    {
        e.ToTable("account_offsets");
        e.HasKey(o => new { o.LoanId, o.OffsetId });
        e.Property(o => o.LoanId).HasColumnName("loan_id");
        e.Property(o => o.OffsetId).HasColumnName("offset_id");
        // One loan each: counted against two, its balance would save interest twice.
        e.HasIndex(o => o.OffsetId).IsUnique();
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(o => o.OffsetId).OnDelete(DeleteBehavior.Restrict);
    }
}
