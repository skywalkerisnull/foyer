using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>What a lot was linked for.</summary>
public enum LinkLotOrigin
{
    /// <summary>Transactions came in, from a file or by hand.</summary>
    Arrived,
    /// <summary>Someone asked for all it is sure of.</summary>
    Asked,
    /// <summary>A person linked one, and it made these certain.</summary>
    Followed,
    /// <summary>A person said the same of these as of one of them.</summary>
    Alike,
    /// <summary>A person said that these passed straight through. The one kind that a person linked and not Prospera.</summary>
    ZeroedOut,
}

/// <summary>Transfers that were linked or marked together, so that they can be undone together at any time. Which they are is on the transactions.</summary>
public sealed class LinkLotEntity
{
    public Guid Id { get; set; }
    public DateTimeOffset At { get; set; }
    public LinkLotOrigin Origin { get; set; }
}

internal sealed class LinkLotConfiguration : IEntityTypeConfiguration<LinkLotEntity>
{
    public void Configure(EntityTypeBuilder<LinkLotEntity> e)
    {
        e.ToTable("link_lots");
        e.HasKey(l => l.Id);
        e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(l => l.At).HasColumnName("at");
        e.Property(l => l.Origin).HasColumnName("origin").HasConversion<string>().HasMaxLength(20);
        e.HasIndex(l => l.At);
    }
}
