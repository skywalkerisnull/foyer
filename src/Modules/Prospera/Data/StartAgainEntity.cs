using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

public enum StartAgainAct { Cleared, PutBack }

/// <summary>
/// One time that Prospera was cleared, or something was put back (<c>StartAgain/KeptCopies</c>). It is never cleared itself, so it refers to nobody by
/// foreign key: people are.
/// </summary>
public sealed class StartAgainEntity
{
    /// <summary>What the request gave, so that the same one sent again finds that it was done.</summary>
    public Guid Id { get; set; }
    /// <summary>Counted up by the database: the order they happened in.</summary>
    public long Order { get; set; }
    public StartAgainAct Act { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>When it was all but saved, by the database's own clock, which writes it. A save that began before is refused: it was meant for what was there then.</summary>
    public DateTimeOffset DoneAt { get; private set; }
    /// <summary>What whoever did it was called then.</summary>
    public required string ByName { get; set; }
    public required string ByIssuer { get; set; }
    public required string BySubject { get; set; }
    /// <summary>For something put back: the event whose copy it was.</summary>
    public Guid? CopyOf { get; set; }
    /// <summary>Until when the copy of what was there just before is kept.</summary>
    public DateTimeOffset KeptUntil { get; set; }
    /// <summary>When that copy was put back or deleted. Null for as long as there is one.</summary>
    public DateTimeOffset? GoneAt { get; set; }
    public int Accounts { get; set; }
    public int Transactions { get; set; }
}

internal sealed class StartAgainConfiguration : IEntityTypeConfiguration<StartAgainEntity>
{
    public void Configure(EntityTypeBuilder<StartAgainEntity> e)
    {
        e.ToTable("start_agains");
        e.HasKey(s => s.Id);
        e.Property(s => s.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(s => s.Order).HasColumnName("order_no").UseIdentityAlwaysColumn();
        e.Property(s => s.Act).HasColumnName("act").HasConversion<string>().HasMaxLength(20);
        e.Property(s => s.At).HasColumnName("at");
        e.Property(s => s.DoneAt).HasColumnName("done_at").HasDefaultValueSql("clock_timestamp()").ValueGeneratedOnAdd();
        e.Property(s => s.ByName).HasColumnName("by_name");
        e.Property(s => s.ByIssuer).HasColumnName("by_issuer");
        e.Property(s => s.BySubject).HasColumnName("by_subject");
        e.Property(s => s.CopyOf).HasColumnName("copy_of");
        e.Property(s => s.KeptUntil).HasColumnName("kept_until");
        e.Property(s => s.GoneAt).HasColumnName("gone_at");
        e.Property(s => s.Accounts).HasColumnName("accounts");
        e.Property(s => s.Transactions).HasColumnName("transactions");
        e.HasIndex(s => s.Order).IsUnique();
    }
}
