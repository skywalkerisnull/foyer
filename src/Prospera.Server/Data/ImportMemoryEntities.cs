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
}

/// <summary>The one key the fingerprints are made with, protected by the app's Data Protection keys, which aren't in the database.</summary>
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

/// <summary>
/// A transaction an import found in its file and passed over because it was there already. Removing the import that saved it
/// keeps it, as this one's, unless told otherwise.
/// </summary>
public sealed class ImportRecognisedEntity
{
    public Guid ImportId { get; set; }
    public Guid TransactionId { get; set; }
}

internal sealed class ImportRecognisedConfiguration : IEntityTypeConfiguration<ImportRecognisedEntity>
{
    public void Configure(EntityTypeBuilder<ImportRecognisedEntity> e)
    {
        e.ToTable("import_recognised");
        e.HasKey(r => new { r.ImportId, r.TransactionId });
        e.Property(r => r.ImportId).HasColumnName("import_id");
        e.Property(r => r.TransactionId).HasColumnName("transaction_id");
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
