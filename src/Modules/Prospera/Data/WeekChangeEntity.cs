using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// One time the home chose another day for its budget weeks to start on (<c>Budgets/WeekRule</c>). The latest is in force; without any it's Monday. Rows are only ever added, and
/// "Start again" neither copies nor clears them: it's how the home counts, not one of its records, and no record depends on it. So it refers to nobody by foreign key.
/// </summary>
public sealed class WeekChangeEntity
{
    /// <summary>1 for the first change, and one more for each after it.</summary>
    public int Number { get; set; }
    public DayOfWeek Starts { get; set; }
    /// <summary>What it was just before.</summary>
    public DayOfWeek Was { get; set; }
    /// <summary>The person's id.</summary>
    public Guid ChangedBy { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
}

internal sealed class WeekChangeConfiguration : IEntityTypeConfiguration<WeekChangeEntity>
{
    public void Configure(EntityTypeBuilder<WeekChangeEntity> e)
    {
        e.ToTable("week_changes", t => t.HasCheckConstraint("ck_week_changes_days", "starts BETWEEN 0 AND 6 AND was BETWEEN 0 AND 6 AND starts <> was"));
        e.HasKey(c => c.Number);
        // The number in a request is one more than what it was drawn up under, so two at once can't both be next.
        e.Property(c => c.Number).HasColumnName("number").ValueGeneratedNever();
        e.Property(c => c.Starts).HasColumnName("starts").HasConversion<short>();
        e.Property(c => c.Was).HasColumnName("was").HasConversion<short>();
        e.Property(c => c.ChangedBy).HasColumnName("changed_by");
        e.Property(c => c.ChangedAt).HasColumnName("changed_at");
    }
}
