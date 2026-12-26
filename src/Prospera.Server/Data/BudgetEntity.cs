using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// The joint budget or one person's. There is exactly one of each, made at start-up or with the person. A change to it, its envelopes or
/// its moves locks its row first.
/// </summary>
public sealed class BudgetEntity
{
    /// <summary>The joint budget's id, the same in every household.</summary>
    public static readonly Guid JointId = new("b0d6e7a0-5a0e-4c3e-9f5b-6a6f696e7400");

    /// <summary><see cref="JointId"/>, or the id of the person whose it is.</summary>
    public Guid Id { get; set; }
    /// <summary>Whose it is; null for the joint one.</summary>
    public Guid? PersonId { get; set; }
    public PersonEntity? Person { get; set; }
    /// <summary>The Monday it starts on. Earlier transactions and moves are ignored.</summary>
    public DateOnly StartWeek { get; set; }
    /// <summary>On the joint budget: the Monday shared spending started; null while it is off.</summary>
    public DateOnly? SharedFrom { get; set; }
    /// <summary>
    /// On a person's budget: what the household owed them on the day shared spending started. <see cref="OwedOpeningEntity"/> is what is read. This is kept in
    /// step for the release before it, in case that has to run again.
    /// </summary>
    public long OwedOpeningCents { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>
/// What one budget owed another on a day that shared spending started. Those of earlier starts stay when it is moved later, so that moving it back loses
/// nothing that someone said. A start has a row for every two budgets, also when nothing was owed.
/// </summary>
public sealed class OwedOpeningEntity
{
    /// <summary>The Monday it started.</summary>
    public DateOnly From { get; set; }
    /// <summary>The two budgets are always the same way round, the joint one as the debtor.</summary>
    public Guid DebtorId { get; set; }
    public Guid CreditorId { get; set; }
    /// <summary>Negative when the creditor owed the debtor.</summary>
    public long Cents { get; set; }
}

/// <summary>Someone's choice about an account, instead of what its kind says.</summary>
public sealed class BudgetAccountEntity
{
    public Guid AccountId { get; set; }
    /// <summary>Whether a budget spends its money.</summary>
    public bool InBudget { get; set; }
}

internal sealed class BudgetConfiguration : IEntityTypeConfiguration<BudgetEntity>
{
    public void Configure(EntityTypeBuilder<BudgetEntity> e)
    {
        e.ToTable("budgets", t =>
        {
            t.HasCheckConstraint("ck_budgets_id_says_whose", $"id = COALESCE(person_id, '{BudgetEntity.JointId}')");
            t.HasCheckConstraint("ck_budgets_start_week", "EXTRACT(ISODOW FROM start_week) = 1");
        });
        e.HasKey(b => b.Id);
        e.Property(b => b.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(b => b.PersonId).HasColumnName("person_id");
        e.Property(b => b.StartWeek).HasColumnName("start_week");
        e.Property(b => b.SharedFrom).HasColumnName("shared_from");
        e.Property(b => b.OwedOpeningCents).HasColumnName("owed_opening_cents");
        e.Property(b => b.Version).IsRowVersion();
        // Someone who can be deleted owns no accounts, so their budget never spent anything.
        e.HasOne(b => b.Person).WithMany().HasForeignKey(b => b.PersonId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(b => b.PersonId).IsUnique().AreNullsDistinct(false);
    }
}

internal sealed class OwedOpeningConfiguration : IEntityTypeConfiguration<OwedOpeningEntity>
{
    public void Configure(EntityTypeBuilder<OwedOpeningEntity> e)
    {
        e.ToTable("owed_openings");
        e.HasKey(o => new { o.From, o.DebtorId, o.CreditorId });
        e.Property(o => o.From).HasColumnName("from_date");
        e.Property(o => o.DebtorId).HasColumnName("debtor_budget_id");
        e.Property(o => o.CreditorId).HasColumnName("creditor_budget_id");
        e.Property(o => o.Cents).HasColumnName("cents");
        e.HasOne<BudgetEntity>().WithMany().HasForeignKey(o => o.DebtorId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<BudgetEntity>().WithMany().HasForeignKey(o => o.CreditorId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class BudgetAccountConfiguration : IEntityTypeConfiguration<BudgetAccountEntity>
{
    public void Configure(EntityTypeBuilder<BudgetAccountEntity> e)
    {
        e.ToTable("budget_accounts");
        e.HasKey(a => a.AccountId);
        e.Property(a => a.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        e.Property(a => a.InBudget).HasColumnName("in_budget");
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}
