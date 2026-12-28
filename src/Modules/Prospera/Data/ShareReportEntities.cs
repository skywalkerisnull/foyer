using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;
using Prospera.Server.Holdings.Reports;

namespace Prospera.Server.Data;

/// <summary>
/// A broker's report brought into a shares account, or held until someone decides. What it brought has its id. Its row is locked before its account's, and
/// that before the securities'.
/// </summary>
public sealed class ShareReportEntity
{
    public Guid Id { get; set; }
    /// <summary>Null only on a draft that hasn't been told yet, or one dropped before it was.</summary>
    public Guid? AccountId { get; set; }
    /// <summary>The file's name without its folder or account numbers.</summary>
    public required string FileName { get; set; }
    public ImportState State { get; set; }
    /// <summary>The person who uploaded it, who may be gone since.</summary>
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The file, only while this is a draft, protected (<see cref="Imports.ImportSecrets"/>). It is large: a list must not load it.</summary>
    public byte[]? Content { get; set; }
    /// <summary>What confirming brought in; all zero before.</summary>
    public int EntryCount { get; set; }
    public int PriceCount { get; set; }
    /// <summary>Securities that weren't here before.</summary>
    public int SecurityCount { get; set; }
    /// <summary>When and by whom it was taken out again, and how much of what it brought stayed; null and zero unless it was.</summary>
    public DateTimeOffset? RemovedAt { get; set; }
    public Guid? RemovedBy { get; set; }
    public int KeptCount { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>What a word under Movement Type means, as a person said. One answer for the household.</summary>
public sealed class MovementWordEntity
{
    /// <summary>In capitals.</summary>
    public required string Word { get; set; }
    /// <summary>What a movement with it becomes; unspecified leaves it out.</summary>
    public HoldingEntryKind Meaning { get; set; }
}

internal sealed class ShareReportConfiguration : IEntityTypeConfiguration<ShareReportEntity>
{
    public void Configure(EntityTypeBuilder<ShareReportEntity> e)
    {
        e.ToTable("share_reports", t =>
        {
            t.HasCheckConstraint("ck_share_reports_only_drafts_have_content", "(state = 'Draft') = (content IS NOT NULL)");
            t.HasCheckConstraint("ck_share_reports_kept_ones_have_an_account", "account_id IS NOT NULL OR state IN ('Draft', 'Discarded')");
        });
        e.HasKey(r => r.Id);
        e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(r => r.AccountId).HasColumnName("account_id");
        e.Property(r => r.FileName).HasColumnName("file_name").HasMaxLength(ImportEntity.FileNameMax);
        e.Property(r => r.State).HasColumnName("state").HasConversion<string>().HasMaxLength(20);
        e.Property(r => r.CreatedBy).HasColumnName("created_by");
        e.Property(r => r.CreatedAt).HasColumnName("created_at");
        e.Property(r => r.Content).HasColumnName("content");
        e.Property(r => r.EntryCount).HasColumnName("entry_count");
        e.Property(r => r.PriceCount).HasColumnName("price_count");
        e.Property(r => r.SecurityCount).HasColumnName("security_count");
        e.Property(r => r.RemovedAt).HasColumnName("removed_at");
        e.Property(r => r.RemovedBy).HasColumnName("removed_by");
        e.Property(r => r.KeptCount).HasColumnName("kept_count");
        e.Property(r => r.Version).IsRowVersion();
        // Only an account without any entry can go, and its old reports with it.
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
        // What the draft cleaner looks for.
        e.HasIndex(r => r.CreatedAt).HasFilter("state = 'Draft'");
    }
}

internal sealed class MovementWordConfiguration : IEntityTypeConfiguration<MovementWordEntity>
{
    public void Configure(EntityTypeBuilder<MovementWordEntity> e)
    {
        e.ToTable("movement_words");
        e.HasKey(w => w.Word);
        e.Property(w => w.Word).HasColumnName("word").HasMaxLength(ReportFile.WordMax);
        e.Property(w => w.Meaning).HasColumnName("meaning").HasConversion<string>().HasMaxLength(20);
    }
}
