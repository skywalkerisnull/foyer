using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Data;

/// <summary>What every part shares, in the schema <c>home</c>. It only gains things from one version to the next: an older part may still be reading it.</summary>
public sealed class HomeDbContext(DbContextOptions<HomeDbContext> options) : DbContext(options)
{
    public const string Schema = "home";

    public DbSet<PersonEntity> People => Set<PersonEntity>();
    public DbSet<PartEntity> Parts => Set<PartEntity>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        model.Entity<PersonEntity>(e =>
        {
            e.ToTable("people", t => t.HasCheckConstraint("ck_people_role", "role IN (1, 2)"));
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(40);
            e.Property(p => p.NameKey).HasColumnName("name_key").HasMaxLength(40);
            e.Property(p => p.Role).HasColumnName("role");
            e.Property(p => p.Colour).HasColumnName("colour");
            e.Property(p => p.Subject).HasColumnName("subject").HasMaxLength(200);
            e.Property(p => p.CreatedAt).HasColumnName("created_at");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(p => p.NameKey).IsUnique();
            e.HasIndex(p => p.Subject).IsUnique();
        });
        model.Entity<PartEntity>(e =>
        {
            e.ToTable("parts");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").HasMaxLength(40);
            e.Property(p => p.IsInstalled).HasColumnName("is_installed").HasDefaultValue(true);
            e.Property(p => p.IsOn).HasColumnName("is_on").HasDefaultValue(true);
            e.Property(p => p.AdultsOnly).HasColumnName("adults_only");
            e.PrimitiveCollection(p => p.Features).HasColumnName("features").HasColumnType("text[]").HasDefaultValueSql("'{}'");
            e.Property(p => p.Instance).HasColumnName("instance");
            e.Property(p => p.SeenAt).HasColumnName("seen_at");
            e.Property(p => p.StartedAt).HasColumnName("started_at");
            e.Property(p => p.Files).HasColumnName("files").HasMaxLength(40).HasDefaultValue("");
        });
        model.Entity<SentChangeEntity>(e =>
        {
            e.ToTable("sent_changes");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.ReceivedAt).HasColumnName("received_at");
            e.HasIndex(c => c.ReceivedAt);
        });
    }
}

/// <summary>A change made offline that has arrived (SentChanges).</summary>
public sealed class SentChangeEntity
{
    public Guid Id { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

public sealed class PersonEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    /// <summary>The name as compared: names are unique ignoring case.</summary>
    public required string NameKey { get; set; }
    /// <summary>1 adult, 2 child. Describes them; what they may do comes from their sign-in.</summary>
    public short Role { get; set; }
    public short Colour { get; set; }
    /// <summary>The sign-in's OIDC subject.</summary>
    public string? Subject { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A part: an adult's choices about it, and the last word from the container running it.</summary>
public sealed class PartEntity
{
    public required string Id { get; set; }
    /// <summary>Whether Foyer's own container is set up with it. A part taken out of the settings leaves its data and this row.</summary>
    public bool IsInstalled { get; set; } = true;
    public bool IsOn { get; set; } = true;
    public bool AdultsOnly { get; set; }
    public string[] Features { get; set; } = [];
    /// <summary>The container that last said it's running, and when. Cleared when it stops.</summary>
    public Guid? Instance { get; set; }
    public DateTimeOffset? SeenAt { get; set; }
    /// <summary>When that container started, by the database's clock.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>A hash of its stylesheets and scripts.</summary>
    public string Files { get; set; } = "";
}
