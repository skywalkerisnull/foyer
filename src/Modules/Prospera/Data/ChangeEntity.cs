using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// One change to one record. Written by <see cref="ChangeRecorder"/> and never edited. It refers to nothing by foreign key: it
/// outlives the record, and may outlive the person.
/// </summary>
public sealed class ChangeEntity
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>Who made it; null when their sign-in was linked to nobody.</summary>
    public Guid? PersonId { get; set; }
    /// <summary>What they were called then.</summary>
    public required string PersonName { get; set; }
    /// <summary>One of <see cref="RecordTypes"/>.</summary>
    public required string RecordType { get; set; }
    public Guid RecordId { get; set; }
    public required string Action { get; set; }
    public List<ChangedFieldEntity> Fields { get; set; } = [];
}

/// <summary>A field's old and new value in a change.</summary>
public sealed class ChangedFieldEntity
{
    public long ChangeId { get; set; }
    /// <summary>Its place among the change's fields.</summary>
    public int Position { get; set; }
    public required string Field { get; set; }
    public string? Old { get; set; }
    public string? New { get; set; }
}

internal sealed class ChangeConfiguration : IEntityTypeConfiguration<ChangeEntity>
{
    public void Configure(EntityTypeBuilder<ChangeEntity> e)
    {
        e.ToTable("changes");
        // Counted up by the database, so it is also the order the list is in.
        e.HasKey(c => c.Id);
        e.Property(c => c.Id).HasColumnName("id").UseIdentityAlwaysColumn();
        e.Property(c => c.At).HasColumnName("at");
        e.Property(c => c.PersonId).HasColumnName("person_id");
        e.Property(c => c.PersonName).HasColumnName("person_name");
        e.Property(c => c.RecordType).HasColumnName("record_type").HasMaxLength(20);
        e.Property(c => c.RecordId).HasColumnName("record_id");
        e.Property(c => c.Action).HasColumnName("action").HasMaxLength(30);
        e.HasMany(c => c.Fields).WithOne().HasForeignKey(f => f.ChangeId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(c => new { c.RecordId, c.Id });
    }
}

internal sealed class ChangedFieldConfiguration : IEntityTypeConfiguration<ChangedFieldEntity>
{
    public void Configure(EntityTypeBuilder<ChangedFieldEntity> e)
    {
        e.ToTable("changed_fields");
        e.HasKey(f => new { f.ChangeId, f.Position });
        e.Property(f => f.ChangeId).HasColumnName("change_id");
        e.Property(f => f.Position).HasColumnName("position");
        e.Property(f => f.Field).HasColumnName("field").HasMaxLength(50);
        e.Property(f => f.Old).HasColumnName("old");
        e.Property(f => f.New).HasColumnName("new");
    }
}
