using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>An amount to have in an account or a set aside envelope, or to bring a debt down to. Its progress is worked out, never stored.</summary>
public sealed class GoalEntity
{
    public const int NameMax = 60;
    public const int Most = 50;

    public Guid Id { get; set; }
    public required string Name { get; set; }
    /// <summary>Null when it is on an envelope. It is on exactly one of the two.</summary>
    public Guid? AccountId { get; set; }
    public Guid? EnvelopeId { get; set; }
    /// <summary>How much to save, or how much may still be owed on a debt.</summary>
    public long TargetCents { get; set; }
    public DateOnly? TargetDate { get; set; }
    /// <summary>From 1. Goals that save in the same account or envelope fill in this order.</summary>
    public int Position { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

internal sealed class GoalConfiguration : IEntityTypeConfiguration<GoalEntity>
{
    public void Configure(EntityTypeBuilder<GoalEntity> e)
    {
        e.ToTable("goals", t =>
        {
            t.HasCheckConstraint("ck_goals_amounts", "target_cents >= 0 AND position > 0");
            t.HasCheckConstraint("ck_goals_place", "num_nonnulls(account_id, envelope_id) = 1");
        });
        e.HasKey(g => g.Id);
        e.Property(g => g.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(g => g.Name).HasColumnName("name").HasMaxLength(GoalEntity.NameMax);
        e.Property(g => g.AccountId).HasColumnName("account_id");
        e.Property(g => g.EnvelopeId).HasColumnName("envelope_id");
        e.Property(g => g.TargetCents).HasColumnName("target_cents");
        e.Property(g => g.TargetDate).HasColumnName("target_date");
        e.Property(g => g.Position).HasColumnName("position");
        e.Property(g => g.Version).IsRowVersion();
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(g => g.AccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<EnvelopeEntity>().WithMany().HasForeignKey(g => g.EnvelopeId).OnDelete(DeleteBehavior.Restrict);
    }
}
