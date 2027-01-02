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
    /// <summary>The bank's own word did, by what someone said it means (<see cref="BankCategoryEntity"/>). A rule or a person replaces it.</summary>
    Bank,
}

/// <summary>Who said which budget a transaction is for.</summary>
public enum ForSource
{
    /// <summary>Nobody did, so its category, its account or the account's owners decide.</summary>
    None,
    Rule,
    /// <summary>A person did, so nothing replaces it.</summary>
    Person,
}

/// <summary>How a transaction came to be a transfer, or stopped being one.</summary>
public enum LinkSource
{
    /// <summary>It never was one, or a person made it one before this was kept.</summary>
    None,
    Person,
    Prospera,
    /// <summary>A person undid it, so Prospera never links it again.</summary>
    Undone,
}

/// <summary>How the purchases a payment to a card was for were chosen.</summary>
public enum Settling
{
    /// <summary>Not yet.</summary>
    None,
    Prospera,
    Person,
    /// <summary>A person said it wasn't for particular purchases.</summary>
    Left,
    /// <summary>A person undid it, so Prospera never chooses for it again.</summary>
    Undone,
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
    public const int ReasonMax = 300;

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
    /// <summary>What it is, when it is money back on its category; only on money in with a spending category.</summary>
    public MoneyBackKind MoneyBack { get; set; }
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
    public LinkSource LinkedBy { get; set; }
    /// <summary>Why Prospera linked or marked it, in words to show; empty when it didn't.</summary>
    public string LinkedReason { get; set; } = "";
    /// <summary>The lot in which Prospera linked or marked it (<see cref="LinkLotEntity"/>); null once a person has said otherwise, and on a side that was marked before its link was made.</summary>
    public Guid? LinkLotId { get; set; }
    /// <summary>The budget a person or a rule said it is for; null when neither did.</summary>
    public Guid? ForBudgetId { get; set; }
    public ForSource ForChosenBy { get; set; }
    /// <summary>On a purchase: the payment that settled it, by the id of its transaction on the card; null when none did.</summary>
    public Guid? SettledBy { get; set; }
    /// <summary>The budget that payment was from, which the purchase is then for unless a person said otherwise.</summary>
    public Guid? SettledFor { get; set; }
    /// <summary>On a payment to a card: how its purchases were chosen.</summary>
    public Settling Settling { get; set; }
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
            t.HasCheckConstraint("ck_transactions_transfer_has_no_category", "category_id IS NULL OR (transfer_account_id IS NULL AND (transfer_id IS NULL OR amount_cents < 0))");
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
        e.Property(t => t.MoneyBack).HasColumnName("money_back").HasConversion<string>().HasMaxLength(20).HasDefaultValue(MoneyBackKind.None);
        e.Property(t => t.Note).HasColumnName("note").HasMaxLength(TransactionEntity.NoteMax);
        e.Property(t => t.ImportId).HasColumnName("import_id");
        e.Property(t => t.BankId).HasColumnName("bank_id").HasMaxLength(255);
        e.Property(t => t.Occurrence).HasColumnName("occurrence");
        e.Property(t => t.TransferId).HasColumnName("transfer_id");
        e.Property(t => t.TransferAccountId).HasColumnName("transfer_account_id");
        e.Property(t => t.IsSplit).HasColumnName("is_split");
        e.Property(t => t.LinkedBy).HasColumnName("linked_by").HasConversion<string>().HasMaxLength(20);
        e.Property(t => t.LinkedReason).HasColumnName("linked_reason").HasMaxLength(TransactionEntity.ReasonMax);
        e.Property(t => t.LinkLotId).HasColumnName("link_lot_id");
        e.Property(t => t.ForBudgetId).HasColumnName("for_budget_id");
        e.Property(t => t.ForChosenBy).HasColumnName("for_chosen_by").HasConversion<string>().HasMaxLength(20);
        e.Property(t => t.SettledBy).HasColumnName("settled_by");
        e.Property(t => t.SettledFor).HasColumnName("settled_for");
        e.Property(t => t.Settling).HasColumnName("settling").HasConversion<string>().HasMaxLength(20);
        e.Property(t => t.Version).IsRowVersion();
        e.Ignore(t => t.IsTransfer);

        e.HasOne<AccountEntity>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(t => t.TransferAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<ImportEntity>().WithMany().HasForeignKey(t => t.ImportId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<LinkLotEntity>().WithMany().HasForeignKey(t => t.LinkLotId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne<CategoryEntity>().WithMany().HasForeignKey(t => t.CategoryId).OnDelete(DeleteBehavior.Restrict);

        // What makes a row in a bank file one that is already here.
        e.HasIndex(t => new { t.AccountId, t.BankId }).IsUnique().HasFilter("bank_id IS NOT NULL");
        e.HasIndex(t => new { t.AccountId, t.Date, t.AmountCents, t.MatchText, t.Occurrence }).IsUnique().HasFilter("bank_id IS NULL");
        // The list, for one account or all, and an account's balance on a date from the index alone. In the database it has the home as well, as every question names that.
        e.HasIndex(t => new { t.AccountId, t.Date, t.Id }).IsDescending(false, true, false).IncludeProperties(t => t.AmountCents);
        e.HasIndex(t => new { t.Date, t.Id }).IsDescending(true, false);
        // Finds the other half of a possible transfer, or of one that went straight through an account.
        e.HasIndex(t => new { t.AmountCents, t.Date }).HasFilter("transfer_account_id IS NULL");
        e.HasIndex(t => t.ImportId).HasFilter("import_id IS NOT NULL");
        e.HasIndex(t => t.TransferId).HasFilter("transfer_id IS NOT NULL");
        // What waits for the other side of a transfer, and what a payment settled.
        e.HasIndex(t => t.TransferAccountId).HasFilter("transfer_account_id IS NOT NULL");
        e.HasIndex(t => t.LinkLotId).HasFilter("link_lot_id IS NOT NULL");
        e.HasIndex(t => t.SettledBy).HasFilter("settled_by IS NOT NULL");
    }
}
