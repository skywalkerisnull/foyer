using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// One person's agreement to AI assistants (ADR-0006): that their own may read what is theirs and joint, and that those of others who agree may read what is theirs. It goes when their sign-in is unlinked, so whoever
/// signs in as them next hasn't agreed.
/// </summary>
public sealed class AssistantAgreementEntity
{
    public Guid PersonId { get; set; }
    public DateTimeOffset AgreedAt { get; set; }
    /// <summary>Settled when they agreed, by <see cref="ProsperaSettings.AgreementLasts"/> as it was then.</summary>
    public DateTimeOffset EndsAt { get; set; }
}

/// <summary>
/// One thing an assistant asked for: never the figures it was given. Like a change, it refers to nothing by foreign key.
/// </summary>
public sealed class AssistantCallEntity
{
    public const int ToolMax = 40;

    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>Whose assistant; null when the sign-in was linked to nobody.</summary>
    public Guid? PersonId { get; set; }
    /// <summary>What they were called then; empty when it was nobody's.</summary>
    public required string PersonName { get; set; }
    /// <summary>One of the tools' names; empty for one that doesn't exist, whose name is the assistant's own words.</summary>
    public required string Tool { get; set; }
    /// <summary>The first and last date it asked about, when it gave them.</summary>
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int Rows { get; set; }
    public bool Refused { get; set; }
}

internal sealed class AssistantAgreementConfiguration : IEntityTypeConfiguration<AssistantAgreementEntity>
{
    public void Configure(EntityTypeBuilder<AssistantAgreementEntity> e)
    {
        e.ToTable("assistant_agreements", t => t.HasCheckConstraint("ck_assistant_agreements_ends", "ends_at > agreed_at"));
        e.HasKey(a => a.PersonId);
        e.Property(a => a.PersonId).HasColumnName("person_id").ValueGeneratedNever();
        e.Property(a => a.AgreedAt).HasColumnName("agreed_at");
        e.Property(a => a.EndsAt).HasColumnName("ends_at");
        e.HasOne<PersonEntity>().WithMany().HasForeignKey(a => a.PersonId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AssistantCallConfiguration : IEntityTypeConfiguration<AssistantCallEntity>
{
    public void Configure(EntityTypeBuilder<AssistantCallEntity> e)
    {
        e.ToTable("assistant_calls");
        e.HasKey(c => c.Id);
        e.Property(c => c.Id).HasColumnName("id").UseIdentityAlwaysColumn();
        e.Property(c => c.At).HasColumnName("at");
        e.Property(c => c.PersonId).HasColumnName("person_id");
        e.Property(c => c.PersonName).HasColumnName("person_name").HasMaxLength(PersonEntity.DisplayNameMax);
        e.Property(c => c.Tool).HasColumnName("tool").HasMaxLength(AssistantCallEntity.ToolMax);
        e.Property(c => c.From).HasColumnName("from_date");
        e.Property(c => c.To).HasColumnName("to_date");
        e.Property(c => c.Rows).HasColumnName("rows");
        e.Property(c => c.Refused).HasColumnName("refused");
        e.HasIndex(c => c.At);
    }
}
