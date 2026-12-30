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
    /// <summary>Null only on a draft that hasn't been told yet, or one dropped before it was.</summary>
    public Guid? AccountId { get; set; }
    /// <summary>The file's name without its folder or account numbers.</summary>
    public required string FileName { get; set; }
    public ImportFormat Format { get; set; }
    public ImportState State { get; set; }
    /// <summary>The person who uploaded it, who may be gone since.</summary>
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The file, only while this is a draft, protected (<see cref="ImportSecrets"/>). It is large: a list must not load it.</summary>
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
    /// <summary>How the account was settled.</summary>
    public ImportAccountMatch Match { get; set; }
    /// <summary>Which of the file's accounts this is, from 0.</summary>
    public int Section { get; set; }
    /// <summary>Shared by the drafts of one file with several accounts.</summary>
    public Guid? GroupId { get; set; }
    /// <summary>The keyed fingerprints of the number and BSB the file gives: never the numbers.</summary>
    public string? FileNumberPrint { get; set; }
    public string? FileBsbPrint { get; set; }
    public string? FileLastFour { get; set; }
    public AccountKind? FileKind { get; set; }
    public string? FileBank { get; set; }
    public string? FileAccountName { get; set; }
    public bool FileEndingFromName { get; set; }
    /// <summary>A person chose the columns, so the account's remembered ones don't replace them.</summary>
    public bool MappingChosen { get; set; }
    /// <summary>Someone said the account is right although the file disagrees with it.</summary>
    public bool MismatchAccepted { get; set; }
    /// <summary>Confirming gave the account its last four digits, which undoing takes back.</summary>
    public bool FilledLastFour { get; set; }
    /// <summary>When and by whom it was removed, and what that took out and left; null and zero unless it was.</summary>
    public DateTimeOffset? RemovedAt { get; set; }
    public Guid? RemovedBy { get; set; }
    public int RemovedCount { get; set; }
    public int KeptCount { get; set; }
    /// <summary>Whether it was confirmed by a version that records which rows it found already there.</summary>
    public bool RecordsShared { get; set; }
    /// <summary>Shared by the drafts prepared together and the imports they become; null otherwise.</summary>
    public Guid? BatchId { get; set; }
    /// <summary>Its account was added for it, so undoing all of the batch takes that away too.</summary>
    public bool MadeAccount { get; set; }
    /// <summary>From when <see cref="ImportLinker"/> may link its transactions: set when they are saved, and taken away in the same save as what that links. Null when it was done.</summary>
    public DateTimeOffset? LinkDue { get; set; }
    /// <summary>How often linking them failed.</summary>
    public short LinkTries { get; set; }
    /// <summary>The account at a bank that it was fetched from, for one that a feed made. Null for a file, and once the connection is gone.</summary>
    public Guid? FeedAccountId { get; set; }
    /// <summary>What the bank's file said the account held after its last row, and that row's day. Null when it said none that could be read, and for imports from before it was kept. Whether the account agrees is worked out.</summary>
    public long? BankBalanceCents { get; set; }
    public DateOnly? BankBalanceOn { get; set; }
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
            // A draft of a file with several accounts reads the group's one copy, in import_files.
            t.HasCheckConstraint("ck_imports_only_drafts_have_content", "(content IS NULL OR state = 'Draft') AND (state <> 'Draft' OR content IS NOT NULL OR group_id IS NOT NULL)");
            t.HasCheckConstraint("ck_imports_kept_ones_have_an_account", "account_id IS NOT NULL OR state IN ('Draft', 'Discarded')");
            t.HasCheckConstraint("ck_imports_opening_whole", "num_nulls(previous_opening_date, previous_opening_balance_cents, new_opening_date, new_opening_balance_cents) IN (0, 4)");
            t.HasCheckConstraint("ck_imports_bank_balance_whole", "num_nulls(bank_balance_cents, bank_balance_on) IN (0, 2)");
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
        e.Property(i => i.Match).HasColumnName("account_match").HasConversion<string>().HasMaxLength(20);
        e.Property(i => i.Section).HasColumnName("section");
        e.Property(i => i.GroupId).HasColumnName("group_id");
        e.Property(i => i.FileNumberPrint).HasColumnName("file_number_print").HasMaxLength(AccountNumberEntity.PrintLength);
        e.Property(i => i.FileBsbPrint).HasColumnName("file_bsb_print").HasMaxLength(AccountNumberEntity.PrintLength);
        e.Property(i => i.FileLastFour).HasColumnName("file_last_four").HasMaxLength(4);
        e.Property(i => i.FileKind).HasColumnName("file_kind").HasConversion<string>().HasMaxLength(20);
        e.Property(i => i.FileBank).HasColumnName("file_bank").HasMaxLength(AccountEntity.InstitutionMax);
        e.Property(i => i.FileAccountName).HasColumnName("file_account_name").HasMaxLength(AccountEntity.NameMax);
        e.Property(i => i.FileEndingFromName).HasColumnName("file_ending_from_name");
        e.Property(i => i.MappingChosen).HasColumnName("mapping_chosen");
        e.Property(i => i.MismatchAccepted).HasColumnName("mismatch_accepted");
        e.Property(i => i.FilledLastFour).HasColumnName("filled_last_four");
        e.Property(i => i.RemovedAt).HasColumnName("removed_at");
        e.Property(i => i.RemovedBy).HasColumnName("removed_by");
        e.Property(i => i.RemovedCount).HasColumnName("removed_count");
        e.Property(i => i.KeptCount).HasColumnName("kept_count");
        e.Property(i => i.RecordsShared).HasColumnName("records_shared");
        e.Property(i => i.BatchId).HasColumnName("batch_id");
        e.Property(i => i.MadeAccount).HasColumnName("made_account").HasDefaultValue(false);
        e.Property(i => i.LinkDue).HasColumnName("link_due");
        e.Property(i => i.LinkTries).HasColumnName("link_tries").HasDefaultValue((short)0);
        e.Property(i => i.FeedAccountId).HasColumnName("feed_account_id");
        e.HasOne<FeedAccountEntity>().WithMany().HasForeignKey(i => i.FeedAccountId).OnDelete(DeleteBehavior.SetNull);
        e.Property(i => i.BankBalanceCents).HasColumnName("bank_balance_cents");
        e.Property(i => i.BankBalanceOn).HasColumnName("bank_balance_on");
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
