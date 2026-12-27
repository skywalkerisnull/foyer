using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>Someone in the household, optionally linked to the sign-in they use.</summary>
public sealed class PersonEntity
{
    public const int DisplayNameMax = 100;

    public Guid Id { get; set; }
    public required string DisplayName { get; set; }
    /// <summary>The OIDC issuer of the linked sign-in; null, with <see cref="Subject"/>, when there is none.</summary>
    public string? Issuer { get; set; }
    /// <summary>Who the issuer says it is: the token's oid, otherwise its sub.</summary>
    public string? Subject { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

internal sealed class PersonConfiguration : IEntityTypeConfiguration<PersonEntity>
{
    public void Configure(EntityTypeBuilder<PersonEntity> e)
    {
        e.ToTable("people", t => t.HasCheckConstraint("ck_people_sign_in_whole", "(issuer IS NULL) = (subject IS NULL)"));
        e.HasKey(p => p.Id);
        e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(p => p.DisplayName).HasColumnName("display_name").HasMaxLength(PersonEntity.DisplayNameMax).IsRequired();
        e.Property(p => p.Issuer).HasColumnName("issuer").HasMaxLength(500);
        e.Property(p => p.Subject).HasColumnName("subject").HasMaxLength(255);
        e.Property(p => p.CreatedAt).HasColumnName("created_at");
        e.Property(p => p.Version).IsRowVersion();
        e.HasIndex(p => new { p.Issuer, p.Subject }).IsUnique();
    }
}
