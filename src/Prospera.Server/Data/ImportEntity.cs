using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;
using Prospera.Server.Imports;

namespace Prospera.Server.Data;

/// <summary>Where a CSV file keeps what, as it is stored: <see cref="Imports.Parsing.CsvMapping"/> with settable columns.</summary>
public sealed class CsvMappingColumns
{
    public bool HasHeader { get; set; }
    public int DateColumn { get; set; }
    public int DescriptionColumn { get; set; }
    public int? AmountColumn { get; set; }
    public int? DebitColumn { get; set; }
    public int? CreditColumn { get; set; }
    public int? BalanceColumn { get; set; }
    public required string DateFormat { get; set; }
    public bool FlipSigns { get; set; }
}

/// <summary>
/// A bank file brought into an account, or held until someone decides. Its row is locked before its state changes, and before
/// the account's.
/// </summary>
public sealed class ImportEntity
{
    public const int FileNameMax = 200;

    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>The file's name without its folder or account numbers.</summary>
    public required string FileName { get; set; }
    public ImportFormat Format { get; set; }
    public ImportState State { get; set; }
    /// <summary>The person who uploaded it, who may be gone since.</summary>
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The file, only while this is a draft. It is large: a list must not load it.</summary>
    public byte[]? Content { get; set; }
    /// <summary>How a CSV file is read; null for other formats, or when it couldn't be guessed.</summary>
    public CsvMappingColumns? Mapping { get; set; }
    /// <summary>The account's opening before this import moved it; null, with the other three, when it didn't.</summary>
    public DateOnly? PreviousOpeningDate { get; set; }
    public long? PreviousOpeningBalanceCents { get; set; }
    /// <summary>What this import moved the opening to. Undo is refused when the account no longer has it.</summary>
    public DateOnly? NewOpeningDate { get; set; }
    public long? NewOpeningBalanceCents { get; set; }
    /// <summary>What confirming did with the rows; all zero before.</summary>
    public int SavedCount { get; set; }
    public int AlreadyImportedCount { get; set; }
    public int DuplicatesLeftOutCount { get; set; }
    public int ProblemCount { get; set; }
    /// <summary>New rows left out by choice.</summary>
    public int LeftOutCount { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>How an account's CSV files are read, from its last confirmed import.</summary>
public sealed class AccountCsvMappingEntity
{
    public Guid AccountId { get; set; }
    public required CsvMappingColumns Mapping { get; set; }
}

internal sealed class ImportConfiguration : IEntityTypeConfiguration<ImportEntity>
{
    public void Configure(EntityTypeBuilder<ImportEntity> e)
    {
        e.ToTable("imports", t =>
        {
            t.HasCheckConstraint("ck_imports_only_drafts_have_content", "(content IS NOT NULL) = (state = 'Draft')");
            t.HasCheckConstraint("ck_imports_opening_whole", "num_nulls(previous_opening_date, previous_opening_balance_cents, new_opening_date, new_opening_balance_cents) IN (0, 4)");
        });
        e.HasKey(i => i.Id);
        e.Property(i => i.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(i => i.AccountId).HasColumnName("account_id");
        e.Property(i => i.FileName).HasColumnName("file_name").HasMaxLength(ImportEntity.FileNameMax);
        e.Property(i => i.Format).HasColumnName("format").HasConversion<string>().HasMaxLength(20);
        e.Property(i => i.State).HasColumnName("state").HasConversion<string>().HasMaxLength(20);
        e.Property(i => i.CreatedBy).HasColumnName("created_by");
        e.Property(i => i.CreatedAt).HasColumnName("created_at");
        e.Property(i => i.Content).HasColumnName("content");
        e.OwnsOne(i => i.Mapping, MapColumns);
        e.Property(i => i.PreviousOpeningDate).HasColumnName("previous_opening_date");
        e.Property(i => i.PreviousOpeningBalanceCents).HasColumnName("previous_opening_balance_cents");
        e.Property(i => i.NewOpeningDate).HasColumnName("new_opening_date");
        e.Property(i => i.NewOpeningBalanceCents).HasColumnName("new_opening_balance_cents");
        e.Property(i => i.SavedCount).HasColumnName("saved_count");
        e.Property(i => i.AlreadyImportedCount).HasColumnName("already_imported_count");
        e.Property(i => i.DuplicatesLeftOutCount).HasColumnName("duplicates_left_out_count");
        e.Property(i => i.ProblemCount).HasColumnName("problem_count");
        e.Property(i => i.LeftOutCount).HasColumnName("left_out_count");
        e.Property(i => i.Version).IsRowVersion();
        // Transactions keep their import, so only an account without any can go, and its old imports with it.
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(i => i.AccountId).OnDelete(DeleteBehavior.Cascade);
        // What the draft cleaner looks for.
        e.HasIndex(i => i.CreatedAt).HasFilter("state = 'Draft'");
    }

    internal static void MapColumns<TOwner>(OwnedNavigationBuilder<TOwner, CsvMappingColumns> m) where TOwner : class
    {
        m.Property(x => x.HasHeader).HasColumnName("csv_has_header");
        m.Property(x => x.DateColumn).HasColumnName("csv_date_column");
        m.Property(x => x.DescriptionColumn).HasColumnName("csv_description_column");
        m.Property(x => x.AmountColumn).HasColumnName("csv_amount_column");
        m.Property(x => x.DebitColumn).HasColumnName("csv_debit_column");
        m.Property(x => x.CreditColumn).HasColumnName("csv_credit_column");
        m.Property(x => x.BalanceColumn).HasColumnName("csv_balance_column");
        m.Property(x => x.DateFormat).HasColumnName("csv_date_format").HasMaxLength(20);
        m.Property(x => x.FlipSigns).HasColumnName("csv_flip_signs");
    }
}

internal sealed class AccountCsvMappingConfiguration : IEntityTypeConfiguration<AccountCsvMappingEntity>
{
    public void Configure(EntityTypeBuilder<AccountCsvMappingEntity> e)
    {
        e.ToTable("account_csv_mappings");
        e.HasKey(m => m.AccountId);
        e.Property(m => m.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        e.OwnsOne(m => m.Mapping, ImportConfiguration.MapColumns);
        e.Navigation(m => m.Mapping).IsRequired();
        e.HasOne<AccountEntity>().WithOne().HasForeignKey<AccountCsvMappingEntity>(m => m.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}
