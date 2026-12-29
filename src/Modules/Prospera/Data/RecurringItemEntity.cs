using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.Server.Data;

/// <summary>Income, a bill or a transfer that comes again and again.</summary>
public sealed class RecurringItemEntity
{
    public const int NameMax = 100;
    public const int TextMax = 200;
    public const int ZoneMax = 64;
    /// <summary>For <see cref="RemindDays"/>: nobody is reminded of it.</summary>
    public const short NeverRemind = -1;
    public const short RemindDaysMax = 28;
    /// <summary>What the API takes for going by the bill's amount again, which is null here.</summary>
    public const short RemindBySize = -2;

    public Guid Id { get; set; }
    public required string Name { get; set; }
    public RecurringKind Kind { get; set; }
    public Guid AccountId { get; set; }
    public AccountEntity Account { get; set; } = null!;
    /// <summary>The other end of a transfer; null for the other kinds.</summary>
    public Guid? OtherAccountId { get; set; }
    public AccountEntity? OtherAccount { get; set; }
    /// <summary>Null for a transfer.</summary>
    public Guid? CategoryId { get; set; }
    public CategoryEntity? Category { get; set; }
    /// <summary>Who earns it, for income that is someone's.</summary>
    public Guid? PersonId { get; set; }
    public PersonEntity? Person { get; set; }
    /// <summary>At least one, always loaded. All have the same sign.</summary>
    public List<RecurringAmountEntity> Amounts { get; set; } = [];
    /// <summary>Never <see cref="Frequency.Once"/>.</summary>
    public Frequency Frequency { get; set; }
    public DateOnly FirstDue { get; set; }
    public DateOnly? LastDue { get; set; }
    /// <summary>What its transactions contain, in the form <see cref="Transactions.MatchText"/> gives.</summary>
    public required string MatchText { get; set; }
    /// <summary>The zone its dates are in, by name, when a person said so. It decides only the words about a due date; null when they go by whoever is looking.</summary>
    public string? TimeZone { get; set; }
    /// <summary>How many days before a bill is due everyone is reminded of it, or <see cref="NeverRemind"/>; null when that goes by its amount.</summary>
    public short? RemindDays { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }

    /// <summary>When it is due. Nothing is due once either account is closed, which must both be loaded.</summary>
    public Schedule Schedule => new(Frequency, FirstDue, new[] { LastDue, Account.ClosedOn, OtherAccount?.ClosedOn }.Min());

    /// <summary>The amount in force on a date: the latest from then or before, and the earliest for anything before them all.</summary>
    public RecurringAmountEntity AmountOn(DateOnly due) => Amounts.Where(a => a.From <= due).MaxBy(a => a.From) ?? Amounts.MinBy(a => a.From)!;

    /// <summary>The amount in force on the next date it is due, a day itself included; on that day when nothing more is due.</summary>
    public RecurringAmountEntity AmountNext(DateOnly day) => AmountOn(Schedule.NextAfter(day.AddDays(-1)) ?? day);
}

/// <summary>What a recurring item comes to each time, from a date until the next amount's.</summary>
public sealed class RecurringAmountEntity
{
    public Guid ItemId { get; set; }
    public DateOnly From { get; set; }
    /// <summary>From the account's side: negative for a bill or a transfer out of it.</summary>
    public long AmountCents { get; set; }
    /// <summary>Whether any amount can pay it.</summary>
    public bool Varies { get; set; }
}

/// <summary>What someone said about one of an item's dates.</summary>
public enum ExceptionKind
{
    /// <summary>It won't happen.</summary>
    Skipped,
    /// <summary>A transaction they chose paid it.</summary>
    PaidBy,
}

/// <summary>A correction to one of an item's dates. It goes when its item or its transaction does.</summary>
public sealed class RecurringExceptionEntity
{
    public Guid ItemId { get; set; }
    public DateOnly Due { get; set; }
    public ExceptionKind Kind { get; set; }
    /// <summary>What paid it; null when it is skipped. One transaction pays one occurrence.</summary>
    public Guid? TransactionId { get; set; }
}

internal sealed class RecurringItemConfiguration : IEntityTypeConfiguration<RecurringItemEntity>
{
    public void Configure(EntityTypeBuilder<RecurringItemEntity> e)
    {
        e.ToTable("recurring_items", t =>
        {
            t.HasCheckConstraint("ck_recurring_items_transfer_has_other_account", "(kind = 'Transfer') = (other_account_id IS NOT NULL) AND (kind = 'Transfer') = (category_id IS NULL)");
            t.HasCheckConstraint("ck_recurring_items_two_accounts", "other_account_id <> account_id");
            t.HasCheckConstraint("ck_recurring_items_match_text", "match_text <> ''");
            t.HasCheckConstraint("ck_recurring_items_recur", "frequency <> 'Once'");
            t.HasCheckConstraint("ck_recurring_items_last_due", "last_due >= first_due");
            t.HasCheckConstraint("ck_recurring_items_remind", "remind_days BETWEEN -1 AND 28");
        });
        e.HasKey(i => i.Id);
        e.Property(i => i.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(i => i.Name).HasColumnName("name").HasMaxLength(RecurringItemEntity.NameMax);
        e.Property(i => i.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(i => i.AccountId).HasColumnName("account_id");
        e.Property(i => i.OtherAccountId).HasColumnName("other_account_id");
        e.Property(i => i.CategoryId).HasColumnName("category_id");
        e.Property(i => i.PersonId).HasColumnName("person_id");
        e.Property(i => i.Frequency).HasColumnName("frequency").HasConversion<string>().HasMaxLength(20);
        e.Property(i => i.FirstDue).HasColumnName("first_due");
        e.Property(i => i.LastDue).HasColumnName("last_due");
        e.Property(i => i.MatchText).HasColumnName("match_text").HasMaxLength(RecurringItemEntity.TextMax);
        e.Property(i => i.TimeZone).HasColumnName("time_zone").HasMaxLength(RecurringItemEntity.ZoneMax);
        e.Property(i => i.RemindDays).HasColumnName("remind_days");
        e.Property(i => i.Version).IsRowVersion();
        e.Ignore(i => i.Schedule);
        e.HasOne(i => i.Account).WithMany().HasForeignKey(i => i.AccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(i => i.OtherAccount).WithMany().HasForeignKey(i => i.OtherAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(i => i.Category).WithMany().HasForeignKey(i => i.CategoryId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(i => i.Person).WithMany().HasForeignKey(i => i.PersonId).OnDelete(DeleteBehavior.SetNull);
        e.HasMany(i => i.Amounts).WithOne().HasForeignKey(a => a.ItemId).OnDelete(DeleteBehavior.Cascade);
        e.Navigation(i => i.Amounts).AutoInclude();
    }
}

internal sealed class RecurringAmountConfiguration : IEntityTypeConfiguration<RecurringAmountEntity>
{
    public void Configure(EntityTypeBuilder<RecurringAmountEntity> e)
    {
        e.ToTable("recurring_amounts", t => t.HasCheckConstraint("ck_recurring_amounts_amount", "amount_cents <> 0"));
        e.HasKey(a => new { a.ItemId, a.From });
        e.Property(a => a.ItemId).HasColumnName("item_id");
        e.Property(a => a.From).HasColumnName("from_date");
        e.Property(a => a.AmountCents).HasColumnName("amount_cents");
        e.Property(a => a.Varies).HasColumnName("varies");
    }
}

internal sealed class RecurringExceptionConfiguration : IEntityTypeConfiguration<RecurringExceptionEntity>
{
    public void Configure(EntityTypeBuilder<RecurringExceptionEntity> e)
    {
        e.ToTable("recurring_exceptions", t => t.HasCheckConstraint("ck_recurring_exceptions_paid_by_one", "(kind = 'PaidBy') = (transaction_id IS NOT NULL)"));
        e.HasKey(x => new { x.ItemId, x.Due });
        e.Property(x => x.ItemId).HasColumnName("item_id");
        e.Property(x => x.Due).HasColumnName("due");
        e.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(x => x.TransactionId).HasColumnName("transaction_id");
        e.HasOne<RecurringItemEntity>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<TransactionEntity>().WithMany().HasForeignKey(x => x.TransactionId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => x.TransactionId).IsUnique();
    }
}
