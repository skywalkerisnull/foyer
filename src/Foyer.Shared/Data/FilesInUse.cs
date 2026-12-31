using Microsoft.EntityFrameworkCore;

namespace Foyer;

/// <summary>
/// Which files a part has, by its own rows. Registered by a part that keeps any, and asked in the background: a file nothing names is removed once it has gone unnamed for as long as whoever runs Foyer says.
/// Until then a database brought back from a backup still finds its files.
/// </summary>
public interface IFilesInUse
{
    string Part { get; }

    /// <summary>With <see cref="FilesToRemove.HasFiles"/> in its model.</summary>
    DbContext Db { get; }

    /// <summary>Every file its rows name.</summary>
    Task<IReadOnlySet<string>> NamesAsync(CancellationToken ct);
}

/// <summary>A file that no row names any more, and since when.</summary>
public sealed class FileToRemoveEntity
{
    public required string Name { get; set; }
    public DateTimeOffset Since { get; set; }
}

public static class FilesToRemove
{
    /// <summary>The part's own table of what's to be removed, in its own schema, so that a row and the word that its files may go are written together.</summary>
    public static void HasFiles(this ModelBuilder model)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.Entity<FileToRemoveEntity>(e =>
        {
            e.ToTable("files_to_remove");
            e.HasKey(f => f.Name);
            e.Property(f => f.Name).HasColumnName("name").HasMaxLength(FileNames.Longest);
            e.Property(f => f.Since).HasColumnName("since");
            e.HasIndex(f => f.Since);
        });
    }

    /// <summary>Says that nothing names these from now on. Call it in the transaction that removes what did.</summary>
    public static Task LetFilesGoAsync(this DbContext db, IEnumerable<string> names, DateTimeOffset now, CancellationToken ct) =>
        db.InsertAllMissingAsync(names.Select(n => new FileToRemoveEntity { Name = FileNames.Check(n), Since = now }), ct);

    /// <summary>Call it before putting these: one that was to go is wanted again. It waits for any that's being removed at this moment.</summary>
    public static Task WantFilesAsync(this DbContext db, IReadOnlyList<string> names, CancellationToken ct) => db.Set<FileToRemoveEntity>().Where(f => names.Contains(f.Name)).ExecuteDeleteAsync(ct);
}
