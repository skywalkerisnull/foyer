using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// A form that was sent (<c>Web/Forms/SentForms</c>), so that sent again it isn't done again. Nothing of what was typed is in it. Like a change, it
/// refers to nothing by foreign key.
/// </summary>
public sealed class SentFormEntity
{
    /// <summary>Longer than a page is left open on a phone.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(60);

    /// <summary>What the page gave the form.</summary>
    public Guid Id { get; set; }
    public Guid PersonId { get; set; }
    /// <summary>A SHA-256 of where it was sent and all that was in it, the last time that it was done.</summary>
    public required byte[] Content { get; set; }
    /// <summary>False from before the work begins until it is over. Still so with no work going on, nobody knows whether it was done.</summary>
    public bool IsDone { get; set; }
    public DateTimeOffset At { get; set; }
}

internal sealed class SentFormConfiguration : IEntityTypeConfiguration<SentFormEntity>
{
    public void Configure(EntityTypeBuilder<SentFormEntity> e)
    {
        e.ToTable("sent_forms");
        e.HasKey(s => new { s.PersonId, s.Id });
        e.Property(s => s.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(s => s.PersonId).HasColumnName("person_id").ValueGeneratedNever();
        e.Property(s => s.Content).HasColumnName("content");
        e.Property(s => s.IsDone).HasColumnName("is_done");
        e.Property(s => s.At).HasColumnName("at");
        e.HasIndex(s => s.At);
    }
}
