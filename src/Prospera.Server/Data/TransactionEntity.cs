using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>Who chose a transaction's category.</summary>
public enum CategorySource
{
    /// <summary>It has none.</summary>
    None,
    /// <summary>A rule did.</summary>
    Rule,
    /// <summary>A person did, so no rule replaces it.</summary>
    Person,
}

/// <summary>
/// Money that moved in or out of an account whose balance comes from transactions. Its account's row is locked before it is
/// added, changed or removed (<see cref="AccountLocks"/>).
/// </summary>
public sealed class TransactionEntity
{
    // Also what keeps the index that finds identical rows under PostgreSQL's limit for one entry.
    public const int DescriptionMax = 500;
    public const int NoteMax = 1000;

    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public DateOnly Date { get; set; }
    /// <summary>Positive for money in, negative for money out.</summary>
    public long AmountCents { get; set; }
    public required string Description { get; set; }
    /// <summary>The description as rules, search and duplicate checks compare it.</summary>
    public required string MatchText { get; set; }
    public Guid? CategoryId { get; set; }
    public CategorySource CategorisedBy { get; set; }
    public string Note { get; set; } = "";
    /// <summary>The import it came from, which fixes its date, amount and description; null when it was added by hand.</summary>
    public Guid? ImportId { get; set; }
    /// <summary>The bank's own id for it, unique in its account; null when the file had none.</summary>
    public string? BankId { get; set; }
    /// <summary>Tells identical transactions without a bank id apart: 1 for the first, 2 for the second.</summary>
    public int Occurrence { get; set; } = 1;
    /// <summary>Shared by the two transactions of a transfer between accounts; null when it isn't one.</summary>
    public Guid? TransferId { get; set; }
    /// <summary>The account at the other end of a transfer when its balance comes from values, so it has no transaction.</summary>
    public Guid? TransferAccountId { get; set; }
    /// <summary>Whether its categories are in its parts (<see cref="TransactionSplitEntity"/>), so it has none of its own.</summary>
    public bool IsSplit { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }

    /// <summary>Whether it only moves money between the household's own accounts, in either form.</summary>
    public bool IsTransfer => TransferId is not null || TransferAccountId is not null;
}

internal sealed class TransactionConfiguration : IEntityTypeConfiguration<TransactionEntity>
{
    public void Configure(EntityTypeBuilder<TransactionEntity> e)
    {
        e.ToTable("transactions", t =>
        {
            t.HasCheckConstraint("ck_transactions_one_transfer_form", "transfer_id IS NULL OR transfer_account_id IS NULL");
            t.HasCheckConstraint("ck_transactions_transfer_has_no_category", "category_id IS NULL OR (transfer_id IS NULL AND transfer_account_id IS NULL)");
            t.HasCheckConstraint("ck_transactions_split_has_no_category", "NOT is_split OR (category_id IS NULL AND transfer_id IS NULL AND transfer_account_id IS NULL)");
            t.HasCheckConstraint("ck_transactions_category_has_source", "(category_id IS NULL) = (categorised_by = 'None')");
        });
        e.HasKey(t => t.Id);
        e.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(t => t.AccountId).HasColumnName("account_id");
        e.Property(t => t.Date).HasColumnName("date");
        e.Property(t => t.AmountCents).HasColumnName("amount_cents");
        e.Property(t => t.Description).HasColumnName("description").HasMaxLength(TransactionEntity.DescriptionMax);
        e.Property(t => t.MatchText).HasColumnName("match_text").HasMaxLength(TransactionEntity.DescriptionMax);
        e.Property(t => t.CategoryId).HasColumnName("category_id");
        e.Property(t => t.CategorisedBy).HasColumnName("categorised_by").HasConversion<string>().HasMaxLength(20);
        e.Property(t => t.Note).HasColumnName("note").HasMaxLength(TransactionEntity.NoteMax);
        e.Property(t => t.ImportId).HasColumnName("import_id");
        e.Property(t => t.BankId).HasColumnName("bank_id").HasMaxLength(255);
        e.Property(t => t.Occurrence).HasColumnName("occurrence");
        e.Property(t => t.TransferId).HasColumnName("transfer_id");
        e.Property(t => t.TransferAccountId).HasColumnName("transfer_account_id");
        e.Property(t => t.IsSplit).HasColumnName("is_split");
        e.Property(t => t.Version).IsRowVersion();
        e.Ignore(t => t.IsTransfer);

        e.HasOne<AccountEntity>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(t => t.TransferAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<ImportEntity>().WithMany().HasForeignKey(t => t.ImportId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<CategoryEntity>().WithMany().HasForeignKey(t => t.CategoryId).OnDelete(DeleteBehavior.Restrict);

        // What makes a row in a bank file one that is already here.
        e.HasIndex(t => new { t.AccountId, t.BankId }).IsUnique().HasFilter("bank_id IS NOT NULL");
        e.HasIndex(t => new { t.AccountId, t.Date, t.AmountCents, t.MatchText, t.Occurrence }).IsUnique().HasFilter("bank_id IS NULL");
        // The list, for one account or all, and an account's balance on a date from the index alone.
        e.HasIndex(t => new { t.AccountId, t.Date, t.Id }).IsDescending(false, true, false).IncludeProperties(t => t.AmountCents);
        e.HasIndex(t => new { t.Date, t.Id }).IsDescending(true, false);
        // Finds the other half of a possible transfer.
        e.HasIndex(t => new { t.AmountCents, t.Date }).HasFilter("transfer_id IS NULL AND transfer_account_id IS NULL");
        e.HasIndex(t => t.ImportId).HasFilter("import_id IS NOT NULL");
        e.HasIndex(t => t.TransferId).HasFilter("transfer_id IS NOT NULL");
    }
}
