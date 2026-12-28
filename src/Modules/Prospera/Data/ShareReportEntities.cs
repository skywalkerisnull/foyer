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
    /// <summary>The last day of any price or trade in it, which its units are as at; null until it is confirmed.</summary>
    public DateOnly? AsAt { get; set; }
    /// <summary>The person who uploaded it, who may be gone since.</summary>
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The file, only while this is a draft, protected (<see cref="Imports.ImportSecrets"/>). It is large: a list must not load it.</summary>
    public byte[]? Content { get; set; }
    /// <summary>What confirming brought in, and what it was handed when another report was taken out; all zero before.</summary>
    public int EntryCount { get; set; }
    public int PriceCount { get; set; }
    /// <summary>Securities that weren't here before.</summary>
    public int SecurityCount { get; set; }
    /// <summary>When and by whom it was taken out again, and how many of its entries stayed or had gone before; null and zero unless it was.</summary>
    public DateTimeOffset? RemovedAt { get; set; }
    public Guid? RemovedBy { get; set; }
    public int KeptCount { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>
/// Something of an earlier report's that a later one has too, or that is part of the units it has. When the earlier one is taken out, the later one gets it. Each row is an entry
/// (<see cref="EntryId"/>), a price (<see cref="PriceDate"/>) or, with neither, the security itself.
/// </summary>
public sealed class ShareReportRecognisedEntity
{
    public Guid Id { get; set; }
    public Guid ShareReportId { get; set; }
    public Guid SecurityId { get; set; }
    public Guid? EntryId { get; set; }
    /// <summary>The day of a price. The price itself may be gone since.</summary>
    public DateOnly? PriceDate { get; set; }
}

/// <summary>
/// One of the broker's accounts that a report is from, as a keyed fingerprint like a bank's (<see cref="AccountNumberEntity"/>): only a report that is brought in says which
/// shares account it belongs to. Gone once the report is dropped or taken out.
/// </summary>
public sealed class ShareReportNumberEntity
{
    public Guid ShareReportId { get; set; }
    public required string NumberPrint { get; set; }
    /// <summary>The key it was made with. Only those of one key can be compared.</summary>
    public int KeyId { get; set; }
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
        e.Property(r => r.AsAt).HasColumnName("as_at");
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

internal sealed class ShareReportRecognisedConfiguration : IEntityTypeConfiguration<ShareReportRecognisedEntity>
{
    public void Configure(EntityTypeBuilder<ShareReportRecognisedEntity> e)
    {
        e.ToTable("share_report_recognised", t => t.HasCheckConstraint("ck_share_report_recognised_one_thing", "entry_id IS NULL OR price_date IS NULL"));
        e.HasKey(r => r.Id);
        e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(r => r.ShareReportId).HasColumnName("share_report_id");
        e.Property(r => r.SecurityId).HasColumnName("security_id");
        e.Property(r => r.EntryId).HasColumnName("entry_id");
        e.Property(r => r.PriceDate).HasColumnName("price_date");
        e.HasOne<ShareReportEntity>().WithMany().HasForeignKey(r => r.ShareReportId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<SecurityEntity>().WithMany().HasForeignKey(r => r.SecurityId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<HoldingEntryEntity>().WithMany().HasForeignKey(r => r.EntryId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ShareReportNumberConfiguration : IEntityTypeConfiguration<ShareReportNumberEntity>
{
    public void Configure(EntityTypeBuilder<ShareReportNumberEntity> e)
    {
        e.ToTable("share_report_numbers");
        e.HasKey(n => new { n.ShareReportId, n.NumberPrint });
        e.Property(n => n.ShareReportId).HasColumnName("share_report_id");
        e.Property(n => n.NumberPrint).HasColumnName("number_print").HasMaxLength(AccountNumberEntity.PrintLength);
        e.Property(n => n.KeyId).HasColumnName("key_id");
        e.HasOne<ShareReportEntity>().WithMany().HasForeignKey(n => n.ShareReportId).OnDelete(DeleteBehavior.Cascade);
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
