using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;

namespace Prospera.Server.Data;

/// <summary>
/// Something the household owns or owes. A write that touches its balance, transactions or values first locks its row
/// (<see cref="AccountLocks"/>), so nothing slips in while it is being closed.
/// </summary>
public sealed class AccountEntity
{
    public const int NameMax = 100;
    public const int InstitutionMax = 100;

    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Institution { get; set; }
    public AccountKind Kind { get; set; }
    public string? LastFour { get; set; }
    public BalanceSource Source { get; set; }
    /// <summary>The day the opening balance is for. Kept but not used while the balance comes from values.</summary>
    public DateOnly OpeningDate { get; set; }
    /// <summary>The balance at the start of the opening date; zero while the balance comes from values.</summary>
    public long OpeningBalanceCents { get; set; }
    /// <summary>The last day it was open; null while it is.</summary>
    public DateOnly? ClosedOn { get; set; }
    /// <summary>The budget what is bought here is usually for; null for the one that owns the account.</summary>
    public Guid? ForBudgetId { get; set; }
    /// <summary>Somebody said that it is paid no interest, though no loan here has it as an offset. While one does it is paid none anyway: see <see cref="Savings.InterestElsewhere"/>.</summary>
    public bool NoInterest { get; set; }
    /// <summary>Its owners, whose shares total 10000 basis points.</summary>
    public List<AccountShareEntity> Shares { get; set; } = [];
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>One owner's part of an account, now and for all of its history.</summary>
public sealed class AccountShareEntity
{
    public Guid AccountId { get; set; }
    public Guid PersonId { get; set; }
    public PersonEntity Person { get; set; } = null!;
    public int BasisPoints { get; set; }
}

/// <summary>
/// An account's value from a date until the next one, or, when its balance comes from transactions, the statement balance on
/// that date.
/// </summary>
public sealed class RecordedValueEntity
{
    public Guid AccountId { get; set; }
    public DateOnly Date { get; set; }
    public long AmountCents { get; set; }
}

internal sealed class AccountConfiguration : IEntityTypeConfiguration<AccountEntity>
{
    public void Configure(EntityTypeBuilder<AccountEntity> e)
    {
        e.ToTable("accounts", t =>
        {
            t.HasCheckConstraint("ck_accounts_closed_after_opening", "closed_on IS NULL OR source = 'Values' OR closed_on >= opening_date");
            t.HasCheckConstraint("ck_accounts_values_have_no_opening", "source <> 'Values' OR opening_balance_cents = 0");
        });
        e.HasKey(a => a.Id);
        e.Property(a => a.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(a => a.Name).HasColumnName("name").HasMaxLength(AccountEntity.NameMax);
        e.Property(a => a.Institution).HasColumnName("institution").HasMaxLength(AccountEntity.InstitutionMax);
        e.Property(a => a.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(a => a.LastFour).HasColumnName("last_four").HasMaxLength(4);
        e.Property(a => a.Source).HasColumnName("source").HasConversion<string>().HasMaxLength(20);
        e.Property(a => a.OpeningDate).HasColumnName("opening_date");
        e.Property(a => a.OpeningBalanceCents).HasColumnName("opening_balance_cents");
        e.Property(a => a.ClosedOn).HasColumnName("closed_on");
        e.Property(a => a.ForBudgetId).HasColumnName("for_budget_id");
        e.Property(a => a.NoInterest).HasColumnName("no_interest").HasDefaultValue(false);
        e.Property(a => a.Version).IsRowVersion();
        e.HasMany(a => a.Shares).WithOne().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AccountShareConfiguration : IEntityTypeConfiguration<AccountShareEntity>
{
    public void Configure(EntityTypeBuilder<AccountShareEntity> e)
    {
        e.ToTable("account_shares", t => t.HasCheckConstraint("ck_account_shares_basis_points", "basis_points BETWEEN 1 AND 10000"));
        e.HasKey(s => new { s.AccountId, s.PersonId });
        e.Property(s => s.AccountId).HasColumnName("account_id");
        e.Property(s => s.PersonId).HasColumnName("person_id");
        e.Property(s => s.BasisPoints).HasColumnName("basis_points");
        e.HasOne(s => s.Person).WithMany().HasForeignKey(s => s.PersonId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RecordedValueConfiguration : IEntityTypeConfiguration<RecordedValueEntity>
{
    public void Configure(EntityTypeBuilder<RecordedValueEntity> e)
    {
        e.ToTable("recorded_values");
        // Also finds the latest value on or before a date.
        e.HasKey(v => new { v.AccountId, v.Date });
        e.Property(v => v.AccountId).HasColumnName("account_id");
        e.Property(v => v.Date).HasColumnName("date");
        e.Property(v => v.AmountCents).HasColumnName("amount_cents");
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(v => v.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
