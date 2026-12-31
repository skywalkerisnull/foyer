using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;

namespace Prospera.Server.Data;

/// <summary>What some money is earned from or spent on.</summary>
public sealed class CategoryEntity
{
    public const int NameMax = 60;

    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Group { get; set; }
    public CategoryKind Kind { get; set; }
    /// <summary>Whether it can no longer be chosen, though what already has it keeps it.</summary>
    public bool Archived { get; set; }
    /// <summary>The budget spending in it is for; null for whoever's account it is.</summary>
    public Guid? ForBudgetId { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>Chooses a category for transactions whose description contains some text. Rules are tried in order of position.</summary>
public sealed class CategoryRuleEntity
{
    public const int TextMax = 200;

    public Guid Id { get; set; }
    /// <summary>The text as it was typed.</summary>
    public required string Text { get; set; }
    /// <summary>The text as it is compared.</summary>
    public required string MatchText { get; set; }
    /// <summary>The only account it works on; null for all.</summary>
    public Guid? AccountId { get; set; }
    public AccountEntity? Account { get; set; }
    public Guid CategoryId { get; set; }
    public CategoryEntity Category { get; set; } = null!;
    /// <summary>The budget what it matches is for; null when the rule doesn't say.</summary>
    public Guid? ForBudgetId { get; set; }
    /// <summary>What the money it matches is, when that is money back on the category. It then matches only money in.</summary>
    public MoneyBackKind MoneyBack { get; set; }
    public int Position { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<CategoryEntity>
{
    public void Configure(EntityTypeBuilder<CategoryEntity> e)
    {
        e.ToTable("categories");
        e.HasKey(c => c.Id);
        e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(c => c.Name).HasColumnName("name").HasMaxLength(CategoryEntity.NameMax);
        e.Property(c => c.Group).HasColumnName("group_name").HasMaxLength(CategoryEntity.NameMax);
        e.Property(c => c.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(c => c.Archived).HasColumnName("archived");
        e.Property(c => c.ForBudgetId).HasColumnName("for_budget_id");
        e.Property(c => c.Version).IsRowVersion();
    }
}

internal sealed class CategoryRuleConfiguration : IEntityTypeConfiguration<CategoryRuleEntity>
{
    public void Configure(EntityTypeBuilder<CategoryRuleEntity> e)
    {
        e.ToTable("category_rules", t => t.HasCheckConstraint("ck_category_rules_match_text", "match_text <> ''"));
        e.HasKey(r => r.Id);
        e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(r => r.Text).HasColumnName("text").HasMaxLength(CategoryRuleEntity.TextMax);
        e.Property(r => r.MatchText).HasColumnName("match_text").HasMaxLength(CategoryRuleEntity.TextMax);
        e.Property(r => r.AccountId).HasColumnName("account_id");
        e.Property(r => r.CategoryId).HasColumnName("category_id");
        e.Property(r => r.MoneyBack).HasColumnName("money_back").HasConversion<string>().HasMaxLength(20).HasDefaultValue(MoneyBackKind.None);
        e.Property(r => r.Position).HasColumnName("position");
        e.Property(r => r.ForBudgetId).HasColumnName("for_budget_id");
        e.Property(r => r.Version).IsRowVersion();
        e.HasOne(r => r.Account).WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(r => r.Category).WithMany().HasForeignKey(r => r.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}
