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
    /// <summary>
    /// Who this is in Foyer (ADR-0014): the one their sign-in is, for as long as there is one. Empty until Foyer knows. Their name here stays their own.
    /// </summary>
    public Guid? HomePersonId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>A row of <c>home.people</c>, to point at with a foreign key. Who they are comes from <see cref="IPeople"/>.</summary>
public sealed class HomePersonRow
{
    public Guid Id { get; set; }
}

internal sealed class HomePersonConfiguration : IEntityTypeConfiguration<HomePersonRow>
{
    public void Configure(EntityTypeBuilder<HomePersonRow> e)
    {
        e.ToTable("people", "home", t => t.ExcludeFromMigrations());
        e.Property(p => p.Id).HasColumnName("id");
    }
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
        e.Property(p => p.HomePersonId).HasColumnName("person_id");
        e.Property(p => p.CreatedAt).HasColumnName("created_at");
        e.Property(p => p.Version).IsRowVersion();
        e.HasIndex(p => new { p.Issuer, p.Subject }).IsUnique();
        e.HasIndex(p => p.HomePersonId).IsUnique();
        // Someone with money here isn't taken out of Foyer under it: Foyer asks first (ProsperaPeople).
        e.HasOne<HomePersonRow>().WithMany().HasForeignKey(p => p.HomePersonId).OnDelete(DeleteBehavior.Restrict);
    }
}
