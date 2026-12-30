using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// The number somebody was told when an assistant of theirs asked to add a rule (<see cref="Auth.AskedCounts"/>). It goes some hours after the last question with it. Neither who nor the text is in it.
/// </summary>
public sealed class RuleCountEntity
{
    /// <summary>A SHA-256 of whose assistant asked and the text.</summary>
    public required byte[] Id { get; set; }
    public int Count { get; set; }
    /// <summary>When no question with this number can be waiting any more.</summary>
    public DateTimeOffset Until { get; set; }
}

internal sealed class RuleCountConfiguration : IEntityTypeConfiguration<RuleCountEntity>
{
    public void Configure(EntityTypeBuilder<RuleCountEntity> e)
    {
        e.ToTable("rule_counts");
        e.HasKey(c => c.Id);
        e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(c => c.Count).HasColumnName("count");
        e.Property(c => c.Until).HasColumnName("until");
    }
}
