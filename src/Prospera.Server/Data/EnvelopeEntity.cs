using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;

namespace Prospera.Server.Data;

/// <summary>A part of a budget with a weekly amount, and what it covers.</summary>
public sealed class EnvelopeEntity
{
    public const int NameMax = 60;

    public Guid Id { get; set; }
    public Guid BudgetId { get; set; }
    public required string Name { get; set; }
    public EnvelopeKind Kind { get; set; }
    /// <summary>What was already set aside when it started.</summary>
    public long OpeningCents { get; set; }
    /// <summary>The Monday it starts on.</summary>
    public DateOnly StartWeek { get; set; }
    /// <summary>The Monday it stops on; null while it goes on.</summary>
    public DateOnly? ArchivedFrom { get; set; }
    public int Position { get; set; }
    public List<EnvelopeAmountEntity> Amounts { get; set; } = [];
    public List<EnvelopeCategoryEntity> Categories { get; set; } = [];
    public List<EnvelopeAccountEntity> Accounts { get; set; } = [];
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>An envelope's weekly amount, from a Monday until the next one.</summary>
public sealed class EnvelopeAmountEntity
{
    public Guid EnvelopeId { get; set; }
    public DateOnly FromWeek { get; set; }
    public long WeeklyCents { get; set; }
}

/// <summary>A category an envelope covers. In one budget it is in one envelope at most, archived ones included.</summary>
public sealed class EnvelopeCategoryEntity
{
    public Guid BudgetId { get; set; }
    public Guid CategoryId { get; set; }
    public CategoryEntity Category { get; set; } = null!;
    public Guid EnvelopeId { get; set; }
}

/// <summary>An account outside the budgets whose transfers an envelope covers, under the same rule.</summary>
public sealed class EnvelopeAccountEntity
{
    public Guid BudgetId { get; set; }
    public Guid AccountId { get; set; }
    public AccountEntity Account { get; set; } = null!;
    public Guid EnvelopeId { get; set; }
}

/// <summary>Money moved between two envelopes of a budget, or between one and what isn't given a job.</summary>
public sealed class EnvelopeMoveEntity
{
    public const int NoteMax = 200;

    public Guid Id { get; set; }
    public Guid BudgetId { get; set; }
    public DateOnly Date { get; set; }
    public Guid? FromEnvelopeId { get; set; }
    public Guid? ToEnvelopeId { get; set; }
    /// <summary>More than zero.</summary>
    public long AmountCents { get; set; }
    public string Note { get; set; } = "";
}

internal sealed class EnvelopeConfiguration : IEntityTypeConfiguration<EnvelopeEntity>
{
    public void Configure(EntityTypeBuilder<EnvelopeEntity> e)
    {
        e.ToTable("envelopes", t =>
        {
            t.HasCheckConstraint("ck_envelopes_start_week", "EXTRACT(ISODOW FROM start_week) = 1");
            t.HasCheckConstraint("ck_envelopes_archived_from", "EXTRACT(ISODOW FROM archived_from) = 1 AND archived_from >= start_week");
        });
        e.HasKey(v => v.Id);
        e.Property(v => v.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(v => v.BudgetId).HasColumnName("budget_id");
        e.Property(v => v.Name).HasColumnName("name").HasMaxLength(EnvelopeEntity.NameMax);
        e.Property(v => v.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(v => v.OpeningCents).HasColumnName("opening_cents");
        e.Property(v => v.StartWeek).HasColumnName("start_week");
        e.Property(v => v.ArchivedFrom).HasColumnName("archived_from");
        e.Property(v => v.Position).HasColumnName("position");
        e.Property(v => v.Version).IsRowVersion();
        e.HasOne<BudgetEntity>().WithMany().HasForeignKey(v => v.BudgetId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(v => v.Amounts).WithOne().HasForeignKey(a => a.EnvelopeId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(v => v.Categories).WithOne().HasForeignKey(c => c.EnvelopeId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(v => v.Accounts).WithOne().HasForeignKey(a => a.EnvelopeId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EnvelopeAmountConfiguration : IEntityTypeConfiguration<EnvelopeAmountEntity>
{
    public void Configure(EntityTypeBuilder<EnvelopeAmountEntity> e)
    {
        e.ToTable("envelope_amounts", t => t.HasCheckConstraint("ck_envelope_amounts_week", "EXTRACT(ISODOW FROM from_week) = 1 AND weekly_cents >= 0"));
        e.HasKey(a => new { a.EnvelopeId, a.FromWeek });
        e.Property(a => a.EnvelopeId).HasColumnName("envelope_id");
        e.Property(a => a.FromWeek).HasColumnName("from_week");
        e.Property(a => a.WeeklyCents).HasColumnName("weekly_cents");
    }
}

internal sealed class EnvelopeCategoryConfiguration : IEntityTypeConfiguration<EnvelopeCategoryEntity>
{
    public void Configure(EntityTypeBuilder<EnvelopeCategoryEntity> e)
    {
        e.ToTable("envelope_categories");
        e.HasKey(c => new { c.BudgetId, c.CategoryId });
        e.Property(c => c.BudgetId).HasColumnName("budget_id");
        e.Property(c => c.CategoryId).HasColumnName("category_id");
        e.Property(c => c.EnvelopeId).HasColumnName("envelope_id");
        e.HasOne(c => c.Category).WithMany().HasForeignKey(c => c.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EnvelopeAccountConfiguration : IEntityTypeConfiguration<EnvelopeAccountEntity>
{
    public void Configure(EntityTypeBuilder<EnvelopeAccountEntity> e)
    {
        e.ToTable("envelope_accounts");
        e.HasKey(a => new { a.BudgetId, a.AccountId });
        e.Property(a => a.BudgetId).HasColumnName("budget_id");
        e.Property(a => a.AccountId).HasColumnName("account_id");
        e.Property(a => a.EnvelopeId).HasColumnName("envelope_id");
        e.HasOne(a => a.Account).WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EnvelopeMoveConfiguration : IEntityTypeConfiguration<EnvelopeMoveEntity>
{
    public void Configure(EntityTypeBuilder<EnvelopeMoveEntity> e)
    {
        e.ToTable("envelope_moves", t =>
        {
            t.HasCheckConstraint("ck_envelope_moves_amount", "amount_cents > 0");
            t.HasCheckConstraint("ck_envelope_moves_two_ends", "COALESCE(from_envelope_id, to_envelope_id) IS NOT NULL AND from_envelope_id IS DISTINCT FROM to_envelope_id");
        });
        e.HasKey(m => m.Id);
        e.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(m => m.BudgetId).HasColumnName("budget_id");
        e.Property(m => m.Date).HasColumnName("date");
        e.Property(m => m.FromEnvelopeId).HasColumnName("from_envelope_id");
        e.Property(m => m.ToEnvelopeId).HasColumnName("to_envelope_id");
        e.Property(m => m.AmountCents).HasColumnName("amount_cents");
        e.Property(m => m.Note).HasColumnName("note").HasMaxLength(EnvelopeMoveEntity.NoteMax);
        e.HasOne<BudgetEntity>().WithMany().HasForeignKey(m => m.BudgetId).OnDelete(DeleteBehavior.Cascade);
        // Envelopes are only ever deleted with their budget.
        e.HasOne<EnvelopeEntity>().WithMany().HasForeignKey(m => m.FromEnvelopeId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<EnvelopeEntity>().WithMany().HasForeignKey(m => m.ToEnvelopeId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(m => new { m.BudgetId, m.Date });
    }
}
