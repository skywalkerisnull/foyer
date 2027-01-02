using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>One table of a copy that "start again" keeps (<c>StartAgain/KeptCopies</c>): which columns it had then, and how many rows there are of it.</summary>
public sealed class KeptTableEntity
{
    /// <summary>The <see cref="StartAgainEntity"/> it was kept at, which is written after it.</summary>
    public Guid CopyId { get; set; }
    public required string Name { get; set; }
    public required string[] Columns { get; set; }
    /// <summary>Each column's type, in PostgreSQL's words: a copy goes back only where every value still fits.</summary>
    public required string[] Types { get; set; }
    public long Rows { get; set; }
}

/// <summary>
/// One row of a copy, as it was. It's JSON because it can be a row of any table, and of a table as it once was: nothing reads what's in it but what puts it back.
/// </summary>
public sealed class KeptRowEntity
{
    public Guid CopyId { get; set; }
    public required string TableName { get; set; }
    public long Number { get; set; }
    public required string Row { get; set; }
}

internal sealed class KeptTableConfiguration : IEntityTypeConfiguration<KeptTableEntity>
{
    public void Configure(EntityTypeBuilder<KeptTableEntity> e)
    {
        e.ToTable("kept_tables");
        e.HasKey(t => new { t.CopyId, t.Name });
        e.Property(t => t.CopyId).HasColumnName("copy_id");
        e.Property(t => t.Name).HasColumnName("name").HasMaxLength(63);
        e.Property(t => t.Columns).HasColumnName("columns");
        e.Property(t => t.Types).HasColumnName("types");
        e.Property(t => t.Rows).HasColumnName("rows");
    }
}

internal sealed class KeptRowConfiguration : IEntityTypeConfiguration<KeptRowEntity>
{
    public void Configure(EntityTypeBuilder<KeptRowEntity> e)
    {
        e.ToTable("kept_rows");
        e.HasKey(r => new { r.CopyId, r.TableName, r.Number });
        e.Property(r => r.CopyId).HasColumnName("copy_id");
        e.Property(r => r.TableName).HasColumnName("table_name").HasMaxLength(63);
        e.Property(r => r.Number).HasColumnName("number");
        e.Property(r => r.Row).HasColumnName("row").HasColumnType("jsonb");
    }
}
