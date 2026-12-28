using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Prospera.Server.Data;

/// <summary>
/// A bank account number that a confirmed import said belongs to an account, as a keyed fingerprint: the number can't be read
/// from it, and it can't be guessed without the key. An account may have several, since cards get new numbers.
/// </summary>
public sealed class AccountNumberEntity
{
    /// <summary>SHA-256 in hex.</summary>
    public const int PrintLength = 64;

    public Guid AccountId { get; set; }
    public required string NumberPrint { get; set; }
    public string? BsbPrint { get; set; }
    /// <summary>The key the fingerprints were made with: a server only sees those made with one it can read.</summary>
    public int KeyId { get; set; }
}

/// <summary>A key fingerprints are made with, protected by the app's Data Protection keys, which aren't in the database.</summary>
public sealed class AccountNumberKeyEntity
{
    public int Id { get; set; }
    public required byte[] ProtectedKey { get; set; }
}

/// <summary>
/// A possible duplicate left out when a file was confirmed: the file's row is the transaction it resembled. Later files pass
/// over the row without asking.
/// </summary>
public sealed class ImportAnswerEntity
{
    public Guid Id { get; set; }
    public Guid ImportId { get; set; }
    public Guid TransactionId { get; set; }
    public DateOnly Date { get; set; }
    public long AmountCents { get; set; }
    public required string MatchText { get; set; }
    public string? BankId { get; set; }
}

/// <summary>A bank id an import gave to a transaction it recognised, so that undoing it can take the id back.</summary>
public sealed class ImportGivenIdEntity
{
    public Guid TransactionId { get; set; }
    public Guid ImportId { get; set; }
    public required string BankId { get; set; }
}

/// <summary>The one copy of a file that several drafts read, one for each account in it. Encrypted, and gone when no draft is left.</summary>
public sealed class ImportFileEntity
{
    /// <summary>The drafts' group.</summary>
    public Guid Id { get; set; }
    public required byte[] Content { get; set; }
}

internal sealed class ImportFileConfiguration : IEntityTypeConfiguration<ImportFileEntity>
{
    public void Configure(EntityTypeBuilder<ImportFileEntity> e)
    {
        e.ToTable("import_files");
        e.HasKey(f => f.Id);
        e.Property(f => f.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(f => f.Content).HasColumnName("content");
    }
}

/// <summary>
/// A transaction an import found in its file and passed over because it was there already. Removing the import that saved it
/// keeps it, as this one's, unless told otherwise.
/// </summary>
public sealed class ImportRecognisedEntity
{
    public Guid ImportId { get; set; }
    public Guid TransactionId { get; set; }
    /// <summary>
    /// How the file wrote it, when that was another way and the row was left out as a repeat; all null when it was the same.
    /// </summary>
    public DateOnly? AsDate { get; set; }
    public string? AsDescription { get; set; }
    public string? AsBankId { get; set; }
    /// <summary>The file's amount, when it wrote another.</summary>
    public long? AsAmountCents { get; set; }
}

internal sealed class ImportRecognisedConfiguration : IEntityTypeConfiguration<ImportRecognisedEntity>
{
    public void Configure(EntityTypeBuilder<ImportRecognisedEntity> e)
    {
        e.ToTable("import_recognised");
        e.HasKey(r => new { r.ImportId, r.TransactionId });
        e.Property(r => r.ImportId).HasColumnName("import_id");
        e.Property(r => r.TransactionId).HasColumnName("transaction_id");
        e.Property(r => r.AsDate).HasColumnName("as_date");
        e.Property(r => r.AsDescription).HasColumnName("as_description").HasMaxLength(TransactionEntity.DescriptionMax);
        e.Property(r => r.AsBankId).HasColumnName("as_bank_id").HasMaxLength(255);
        e.HasOne<ImportEntity>().WithMany().HasForeignKey(r => r.ImportId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<TransactionEntity>().WithMany().HasForeignKey(r => r.TransactionId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(r => r.TransactionId);
    }
}

internal sealed class AccountNumberConfiguration : IEntityTypeConfiguration<AccountNumberEntity>
{
    public void Configure(EntityTypeBuilder<AccountNumberEntity> e)
    {
        e.ToTable("account_numbers");
        e.HasKey(n => new { n.AccountId, n.NumberPrint });
        e.Property(n => n.AccountId).HasColumnName("account_id");
        e.Property(n => n.NumberPrint).HasColumnName("number_print").HasMaxLength(AccountNumberEntity.PrintLength);
        e.Property(n => n.BsbPrint).HasColumnName("bsb_print").HasMaxLength(AccountNumberEntity.PrintLength);
        e.Property(n => n.KeyId).HasColumnName("key_id");
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(n => n.AccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(n => n.NumberPrint);
    }
}

internal sealed class AccountNumberKeyConfiguration : IEntityTypeConfiguration<AccountNumberKeyEntity>
{
    public void Configure(EntityTypeBuilder<AccountNumberKeyEntity> e)
    {
        e.ToTable("account_number_keys");
        e.HasKey(k => k.Id);
        e.Property(k => k.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(k => k.ProtectedKey).HasColumnName("protected_key");
    }
}

internal sealed class ImportAnswerConfiguration : IEntityTypeConfiguration<ImportAnswerEntity>
{
    public void Configure(EntityTypeBuilder<ImportAnswerEntity> e)
    {
        e.ToTable("import_answers");
        e.HasKey(a => a.Id);
        e.Property(a => a.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(a => a.ImportId).HasColumnName("import_id");
        e.Property(a => a.TransactionId).HasColumnName("transaction_id");
        e.Property(a => a.Date).HasColumnName("date");
        e.Property(a => a.AmountCents).HasColumnName("amount_cents");
        e.Property(a => a.MatchText).HasColumnName("match_text").HasMaxLength(TransactionEntity.DescriptionMax);
        e.Property(a => a.BankId).HasColumnName("bank_id").HasMaxLength(255);
        e.HasOne<ImportEntity>().WithMany().HasForeignKey(a => a.ImportId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<TransactionEntity>().WithMany().HasForeignKey(a => a.TransactionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ImportGivenIdConfiguration : IEntityTypeConfiguration<ImportGivenIdEntity>
{
    public void Configure(EntityTypeBuilder<ImportGivenIdEntity> e)
    {
        e.ToTable("import_given_ids");
        // A transaction has one bank id, so it was given once.
        e.HasKey(g => g.TransactionId);
        e.Property(g => g.TransactionId).HasColumnName("transaction_id");
        e.Property(g => g.ImportId).HasColumnName("import_id");
        e.Property(g => g.BankId).HasColumnName("bank_id").HasMaxLength(255);
        e.HasOne<ImportEntity>().WithMany().HasForeignKey(g => g.ImportId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<TransactionEntity>().WithOne().HasForeignKey<ImportGivenIdEntity>(g => g.TransactionId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>What one of the bank's own words for a category means in this household.</summary>
public sealed class BankCategoryEntity
{
    public const int NameMax = 100;

    /// <summary>The word as it is compared: <see cref="Imports.BankWords.Key"/>.</summary>
    public required string Name { get; set; }
    /// <summary>Null to leave its transactions unsorted.</summary>
    public Guid? CategoryId { get; set; }
}

internal sealed class BankCategoryConfiguration : IEntityTypeConfiguration<BankCategoryEntity>
{
    public void Configure(EntityTypeBuilder<BankCategoryEntity> e)
    {
        e.ToTable("bank_categories");
        e.HasKey(c => c.Name);
        e.Property(c => c.Name).HasColumnName("name").HasMaxLength(BankCategoryEntity.NameMax);
        e.Property(c => c.CategoryId).HasColumnName("category_id");
        // Forgotten with its category, so that it is asked again.
        e.HasOne<CategoryEntity>().WithMany().HasForeignKey(c => c.CategoryId).OnDelete(DeleteBehavior.Cascade);
    }
}
