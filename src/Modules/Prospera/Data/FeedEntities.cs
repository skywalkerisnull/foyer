using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Contracts.V1;
using Prospera.Server.Feeds;

namespace Prospera.Server.Data;

/// <summary>A connection to a company that reads banks, such as BankSync. Without one, nothing is ever fetched.</summary>
public sealed class FeedConnectionEntity
{
    public const int NameMax = 60;
    public const int AddressMax = 500;

    public Guid Id { get; set; }
    /// <summary>The provider's <see cref="FeedProviderInfo.Id"/>.</summary>
    public required string Provider { get; set; }
    public required string Name { get; set; }
    /// <summary>Prospera's own person, and none of Foyer's. Null once they are gone.</summary>
    public Guid? AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    /// <summary>What was typed, protected (<see cref="FeedSecrets"/>). Null after it was taken from a kept copy: then it has to be typed again.</summary>
    public byte[]? Secret { get; set; }
    /// <summary>What the provider counts its limit by, as a print: connections with the same share a pace.</summary>
    public required string LimitedBy { get; set; }
    /// <summary>The key can do more than read, which the page says.</summary>
    public bool CanDoMore { get; set; }
    /// <summary>Somebody paused it.</summary>
    public bool IsPaused { get; set; }
    /// <summary>What is wrong with all of it; null when nothing is.</summary>
    public FeedTrouble? Trouble { get; set; }
    /// <summary>When its banks and accounts were last listed; null until they first were.</summary>
    public DateTimeOffset? ListedAt { get; set; }
    /// <summary>When it last answered as it should.</summary>
    public DateTimeOffset? AnsweredAt { get; set; }
    /// <summary>PostgreSQL's xmin: changes on every save, so a save made from an older copy is refused.</summary>
    public uint Version { get; set; }
}

/// <summary>A bank that a connection reads, once for each login there.</summary>
public sealed class FeedBankEntity
{
    public Guid Id { get; set; }
    public Guid ConnectionId { get; set; }
    /// <summary>A print of the provider's id of it, to know it by. It could be made from an account number, as a payment's could.</summary>
    public required string RefPrint { get; set; }
    /// <summary>That id itself, to ask by, protected (<see cref="FeedSecrets.ProtectRef"/>).</summary>
    public required byte[] Ref { get; set; }
    public string? Name { get; set; }
    public FeedTrouble? Trouble { get; set; }
    /// <summary>Where to approve it again, when the provider gave an address of its own.</summary>
    public string? FixAt { get; set; }
    public DateTimeOffset? ApprovedUntil { get; set; }
}

/// <summary>How far an account at a bank has come. The names are stored.</summary>
public enum FeedAccountState
{
    /// <summary>Nobody has said yet what it is here.</summary>
    New,
    /// <summary>Somebody said to leave it.</summary>
    LeftOut,
    /// <summary>It was matched, and its first fetch has to be looked at before anything is saved.</summary>
    First,
    /// <summary>It goes by itself.</summary>
    On,
    /// <summary>Somebody took out what it brought. Starting it again shows the next fetch, as the first.</summary>
    TakenOut,
}

/// <summary>An account at a bank, and which of ours it is.</summary>
public sealed class FeedAccountEntity
{
    public Guid Id { get; set; }
    public Guid BankId { get; set; }
    /// <summary>A print of the provider's id of it, to know it by. It could be made from an account number, as a payment's could.</summary>
    public required string RefPrint { get; set; }
    /// <summary>That id itself, to ask by, protected (<see cref="FeedSecrets.ProtectRef"/>).</summary>
    public required byte[] Ref { get; set; }
    public string? Name { get; set; }
    public string? LastFour { get; set; }
    public AccountKind? Kind { get; set; }
    /// <summary>Keyed fingerprints of its number and BSB, as a bank file's are kept: never the numbers.</summary>
    public string? NumberPrint { get; set; }
    public string? BsbPrint { get; set; }
    /// <summary>False when it isn't in Australian dollars.</summary>
    public bool IsOurCurrency { get; set; } = true;
    /// <summary>Whether the bank had it when it was last asked.</summary>
    public bool IsThere { get; set; } = true;
    /// <summary>The account it is here. No account has two.</summary>
    public Guid? AccountId { get; set; }
    public FeedAccountState State { get; set; }
    /// <summary>Where the first fetch begins, when somebody chose, and afterwards where it did begin: nothing before that is fetched.</summary>
    public DateOnly? FetchFrom { get; set; }
    /// <summary>Whether its amounts are the other way round from ours; null until that is known.</summary>
    public bool? AmountsTurned { get; set; }
    /// <summary>The same of its balance.</summary>
    public bool? BalanceTurned { get; set; }
    public FeedTrouble? Trouble { get; set; }
    /// <summary>The last day that is known to be here whole. Only a fetch that was whole, and is saved or had nothing new, moves it.</summary>
    public DateOnly? CoveredTo { get; set; }
    /// <summary>When what is here was last held against a whole answer: the time of the last fetch that was, and that is saved or had nothing new.</summary>
    public DateTimeOffset? SettledAt { get; set; }
    /// <summary>Prints of the payments that couldn't be read and that somebody has gone on without, so that the same ones aren't asked about each day.</summary>
    public string[] UnreadAccepted { get; set; } = [];
    /// <summary>When it first answered with nothing at all, where there usually is something: not believed that day. Null once there is something again.</summary>
    public DateOnly? DoubtedOn { get; set; }
    /// <summary>When it first said that the account is here whole for many more days than before: not believed that day, since a provider can be behind. Null once it isn't so many.</summary>
    public DateOnly? LeapOn { get; set; }
    /// <summary>Where the first fetch after a long stop began, and until when each one begins there again: the provider may still lack some of those days.</summary>
    public DateOnly? StopFrom { get; set; }
    public DateOnly? StopUntil { get; set; }
    /// <summary>Somebody was told that the next fetch with something new is shown before it is saved.</summary>
    public bool ShowNext { get; set; }
    public DateTimeOffset? FetchedAt { get; set; }
    /// <summary>When its list of pending payments (<see cref="FeedPendingEntity"/>) was read whole; null when there is none.</summary>
    public DateTimeOffset? PendingReadAt { get; set; }
    /// <summary>When a fetch last found something else than the one before: a provider can go on giving old answers.</summary>
    public DateOnly? MovedOn { get; set; }
    /// <summary>What the bank said last that it comes to, as it was signed there.</summary>
    public long? BalanceCents { get; set; }
    public DateTimeOffset? BalanceAsOf { get; set; }
    /// <summary>Since when, and for how many fetches running, that isn't what it comes to here.</summary>
    public DateOnly? OffSince { get; set; }
    public int OffCount { get; set; }
    /// <summary>What ours was over the bank's by at the last of those, and since when and for how many running it has been just that. An opening that is out differs steadily, and payments on their way don't.</summary>
    public long? SameCents { get; set; }
    public DateOnly? SameSince { get; set; }
    public int SameCount { get; set; }
    /// <summary>How far it was here whole when the two last agreed. While they differ, each fetch begins before that.</summary>
    public DateOnly? AgreedTo { get; set; }
    public uint Version { get; set; }

    /// <summary>Counts for how many fetches the bank's balance hasn't been ours, and by the same amount.</summary>
    /// <param name="over">What ours is over the bank's by.</param>
    /// <param name="today">The day at home.</param>
    internal void Compared(long over, DateOnly today)
    {
        if (over == 0)
        {
            (OffSince, OffCount, SameCents, SameSince, SameCount, AgreedTo) = (null, 0, null, null, 0, CoveredTo);
            return;
        }

        // Without OffSince the counting began anew, as after a correction.
        (SameSince, SameCount) = OffSince is not null && SameCents == over ? (SameSince, SameCount + 1) : (today, 1);
        (OffSince, OffCount, SameCents) = (OffSince ?? today, OffCount + 1, over);
    }

    /// <summary>
    /// Goes on without payments that couldn't be read, once the balances have been compared. Those from before are kept while the balances differ, also when no fetch goes back to their day any more: they are missing here still.
    /// </summary>
    /// <param name="unread">The prints of those in this fetch.</param>
    /// <param name="isAnswered">Whether somebody saw them and went on.</param>
    internal void GoOnWithout(IReadOnlyList<string> unread, bool isAnswered)
    {
        string[] still = OffSince is null ? [.. UnreadAccepted.Intersect(unread)] : UnreadAccepted;
        UnreadAccepted = isAnswered ? [.. unread, .. still.Except(unread)] : still;
    }

    /// <summary>Where its next fetch begins.</summary>
    /// <param name="last">Its last payment here that came from a bank.</param>
    /// <param name="today">The day at home.</param>
    internal DateOnly NextFrom(DateOnly? last, DateOnly today) =>
        FeedDays.From(State == FeedAccountState.First, FetchFrom, last, CoveredTo, today, new(LeapOn, StopFrom, StopUntil), OffSince is null ? null : AgreedTo);
}

/// <summary>
/// An id that a feed has for a payment that is here, beside whatever id a file gave it (<see cref="TransactionEntity.BankId"/>). With one, the payment is known for certain whatever the words and the
/// day. A payment has several when the provider changed them.
/// </summary>
public sealed class FeedIdEntity
{
    public Guid AccountId { get; set; }
    /// <summary>As <see cref="FeedIds"/> writes it.</summary>
    public required string FeedId { get; set; }
    public Guid TransactionId { get; set; }
    /// <summary>The import that gave it, which takes it off again when it is undone.</summary>
    public Guid ImportId { get; set; }
    /// <summary>Since when the bank no longer shows it; null while it does.</summary>
    public DateOnly? GoneOn { get; set; }
    /// <summary>How the bank wrote it, when a person took it for the transaction, so that it can still be said to be another; all three null otherwise.</summary>
    public DateOnly? SaidDate { get; set; }
    public long? SaidCents { get; set; }
    public string? SaidWords { get; set; }
    /// <summary>The bank's own day and amount, and a print of its words (<see cref="FeedPrints.Words"/>), as it last gave them. The transaction may be a file's or a person's, and say it in another way.</summary>
    public DateOnly? BankDate { get; set; }
    public long? BankCents { get; set; }
    public string? BankWords { get; set; }
    /// <summary>The provider's own word for the kind of payment, as it last gave it; null when it gave none. Only a suggestion is made of it (<see cref="Categories.ProviderCategories"/>).</summary>
    public string? BankCategory { get; set; }
}

/// <summary>A payment that a person didn't want from a feed, which no fetch brings back. It is by our account, so that it outlives the connection.</summary>
public sealed class FeedLeftOutEntity
{
    public Guid AccountId { get; set; }
    public required string FeedId { get; set; }
    /// <summary>One for all the ids of a payment, which are left out and brought back together.</summary>
    public Guid Payment { get; set; }
    /// <summary>The bank's day and amount.</summary>
    public DateOnly Date { get; set; }
    public long AmountCents { get; set; }
    /// <summary>What it was called here.</summary>
    public required string Description { get; set; }
    /// <summary>A print of the bank's words.</summary>
    public string? BankWords { get; set; }
}

/// <summary>
/// A payment on its way, as the bank said it last. It is no transaction and never becomes one: the whole list is replaced each time, and the payment comes by itself once it is settled. Only
/// <see cref="PendingPayments"/> reads it.
/// </summary>
public sealed class FeedPendingEntity
{
    public Guid FeedAccountId { get; set; }
    /// <summary>Its place in the answer: the bank may give two that look the same.</summary>
    public int Place { get; set; }
    /// <summary>As <see cref="FeedIds"/> writes it; null when the provider gave none.</summary>
    public string? FeedId { get; set; }
    public DateOnly Date { get; set; }
    /// <summary>As the provider signs it.</summary>
    public long AmountCents { get; set; }
    public required string Description { get; set; }
}

/// <summary>When a connection is next asked, and which server is at it.</summary>
public sealed class FeedTurnEntity
{
    public Guid ConnectionId { get; set; }
    public DateTimeOffset DueAt { get; set; }
    /// <summary>The round that has it. Nobody else touches the connection until <see cref="ClaimedUntil"/>, and a round that has lost it saves nothing.</summary>
    public Guid? ClaimedBy { get; set; }
    public DateTimeOffset? ClaimedUntil { get; set; }
    /// <summary>How many rounds running didn't get an answer.</summary>
    public int Failures { get; set; }
}

/// <summary>When a provider may next be called, by what it counts its limit by.</summary>
public sealed class FeedPaceEntity
{
    public required string LimitedBy { get; set; }
    public DateTimeOffset NextCallAt { get; set; }
}

internal sealed class FeedConnectionConfiguration : IEntityTypeConfiguration<FeedConnectionEntity>
{
    public void Configure(EntityTypeBuilder<FeedConnectionEntity> e)
    {
        e.ToTable("feed_connections");
        e.HasKey(c => c.Id);
        e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(c => c.Provider).HasColumnName("provider").HasMaxLength(FeedIds.ProviderMax);
        e.Property(c => c.Name).HasColumnName("name").HasMaxLength(FeedConnectionEntity.NameMax);
        e.Property(c => c.AddedBy).HasColumnName("added_by");
        e.Property(c => c.AddedAt).HasColumnName("added_at");
        e.Property(c => c.Secret).HasColumnName("secret");
        e.Property(c => c.LimitedBy).HasColumnName("limited_by").HasMaxLength(64);
        e.Property(c => c.CanDoMore).HasColumnName("can_do_more");
        e.Property(c => c.IsPaused).HasColumnName("is_paused");
        e.Property(c => c.Trouble).HasColumnName("trouble").HasConversion<string>().HasMaxLength(20);
        e.Property(c => c.ListedAt).HasColumnName("listed_at");
        e.Property(c => c.AnsweredAt).HasColumnName("answered_at");
        e.Property(c => c.Version).IsRowVersion();
        e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.AddedBy).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class FeedBankConfiguration : IEntityTypeConfiguration<FeedBankEntity>
{
    public void Configure(EntityTypeBuilder<FeedBankEntity> e)
    {
        e.ToTable("feed_banks");
        e.HasKey(b => b.Id);
        e.Property(b => b.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(b => b.ConnectionId).HasColumnName("connection_id");
        e.Property(b => b.RefPrint).HasColumnName("ref_print").HasMaxLength(64);
        e.Property(b => b.Ref).HasColumnName("ref");
        e.Property(b => b.Name).HasColumnName("name").HasMaxLength(AccountEntity.InstitutionMax);
        e.Property(b => b.Trouble).HasColumnName("trouble").HasConversion<string>().HasMaxLength(20);
        e.Property(b => b.FixAt).HasColumnName("fix_at").HasMaxLength(FeedConnectionEntity.AddressMax);
        e.Property(b => b.ApprovedUntil).HasColumnName("approved_until");
        e.HasOne<FeedConnectionEntity>().WithMany().HasForeignKey(b => b.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(b => new { b.ConnectionId, b.RefPrint }).IsUnique();
    }
}

internal sealed class FeedAccountConfiguration : IEntityTypeConfiguration<FeedAccountEntity>
{
    public void Configure(EntityTypeBuilder<FeedAccountEntity> e)
    {
        e.ToTable("feed_accounts");
        e.HasKey(a => a.Id);
        e.Property(a => a.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(a => a.BankId).HasColumnName("bank_id");
        e.Property(a => a.RefPrint).HasColumnName("ref_print").HasMaxLength(64);
        e.Property(a => a.Ref).HasColumnName("ref");
        e.Property(a => a.Name).HasColumnName("name").HasMaxLength(AccountEntity.NameMax);
        e.Property(a => a.LastFour).HasColumnName("last_four").HasMaxLength(4);
        e.Property(a => a.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(20);
        e.Property(a => a.NumberPrint).HasColumnName("number_print").HasMaxLength(AccountNumberEntity.PrintLength);
        e.Property(a => a.BsbPrint).HasColumnName("bsb_print").HasMaxLength(AccountNumberEntity.PrintLength);
        e.Property(a => a.IsOurCurrency).HasColumnName("is_our_currency");
        e.Property(a => a.IsThere).HasColumnName("is_there");
        e.Property(a => a.AccountId).HasColumnName("account_id");
        e.Property(a => a.State).HasColumnName("state").HasConversion<string>().HasMaxLength(20);
        e.Property(a => a.FetchFrom).HasColumnName("fetch_from");
        e.Property(a => a.AmountsTurned).HasColumnName("amounts_turned");
        e.Property(a => a.BalanceTurned).HasColumnName("balance_turned");
        e.Property(a => a.Trouble).HasColumnName("trouble").HasConversion<string>().HasMaxLength(20);
        e.Property(a => a.CoveredTo).HasColumnName("covered_to");
        e.Property(a => a.SettledAt).HasColumnName("settled_at");
        e.Property(a => a.UnreadAccepted).HasColumnName("unread_accepted");
        e.Property(a => a.DoubtedOn).HasColumnName("doubted_on");
        e.Property(a => a.LeapOn).HasColumnName("leap_on");
        e.Property(a => a.StopFrom).HasColumnName("stop_from");
        e.Property(a => a.StopUntil).HasColumnName("stop_until");
        e.Property(a => a.AgreedTo).HasColumnName("agreed_to");
        e.Property(a => a.ShowNext).HasColumnName("show_next");
        e.Property(a => a.FetchedAt).HasColumnName("fetched_at");
        e.Property(a => a.PendingReadAt).HasColumnName("pending_read_at");
        e.Property(a => a.MovedOn).HasColumnName("moved_on");
        e.Property(a => a.BalanceCents).HasColumnName("balance_cents");
        e.Property(a => a.BalanceAsOf).HasColumnName("balance_as_of");
        e.Property(a => a.OffSince).HasColumnName("off_since");
        e.Property(a => a.OffCount).HasColumnName("off_count");
        e.Property(a => a.SameCents).HasColumnName("same_cents");
        e.Property(a => a.SameSince).HasColumnName("same_since");
        e.Property(a => a.SameCount).HasColumnName("same_count");
        e.Property(a => a.Version).IsRowVersion();
        e.HasOne<FeedBankEntity>().WithMany().HasForeignKey(a => a.BankId).OnDelete(DeleteBehavior.Cascade);
        // An account that is deleted had nothing in it, so its feed only has to be matched again.
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.SetNull);
        e.HasIndex(a => new { a.BankId, a.RefPrint }).IsUnique();
        e.HasIndex(a => a.AccountId).IsUnique().HasFilter("account_id IS NOT NULL");
    }
}

internal sealed class FeedIdConfiguration : IEntityTypeConfiguration<FeedIdEntity>
{
    public void Configure(EntityTypeBuilder<FeedIdEntity> e)
    {
        e.ToTable("feed_ids");
        e.HasKey(i => new { i.AccountId, i.FeedId });
        e.Property(i => i.AccountId).HasColumnName("account_id");
        e.Property(i => i.FeedId).HasColumnName("feed_id").HasMaxLength(FeedIds.Max);
        e.Property(i => i.TransactionId).HasColumnName("transaction_id");
        e.Property(i => i.ImportId).HasColumnName("import_id");
        e.Property(i => i.GoneOn).HasColumnName("gone_on");
        e.Property(i => i.SaidDate).HasColumnName("said_date");
        e.Property(i => i.SaidCents).HasColumnName("said_cents");
        e.Property(i => i.SaidWords).HasColumnName("said_words").HasMaxLength(TransactionEntity.DescriptionMax);
        e.Property(i => i.BankDate).HasColumnName("bank_date");
        e.Property(i => i.BankCents).HasColumnName("bank_cents");
        e.Property(i => i.BankWords).HasColumnName("bank_words").HasMaxLength(64);
        e.Property(i => i.BankCategory).HasColumnName("bank_category").HasMaxLength(Categories.ProviderCategories.WordMax);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(i => i.AccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<TransactionEntity>().WithMany().HasForeignKey(i => i.TransactionId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<ImportEntity>().WithMany().HasForeignKey(i => i.ImportId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FeedLeftOutConfiguration : IEntityTypeConfiguration<FeedLeftOutEntity>
{
    public void Configure(EntityTypeBuilder<FeedLeftOutEntity> e)
    {
        e.ToTable("feed_left_out");
        e.HasKey(l => new { l.AccountId, l.FeedId });
        e.Property(l => l.AccountId).HasColumnName("account_id");
        e.Property(l => l.FeedId).HasColumnName("feed_id").HasMaxLength(FeedIds.Max);
        e.Property(l => l.Payment).HasColumnName("payment");
        e.Property(l => l.BankWords).HasColumnName("bank_words").HasMaxLength(64);
        e.Property(l => l.Date).HasColumnName("date");
        e.Property(l => l.AmountCents).HasColumnName("amount_cents");
        e.Property(l => l.Description).HasColumnName("description").HasMaxLength(TransactionEntity.DescriptionMax);
        e.HasOne<AccountEntity>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FeedPendingConfiguration : IEntityTypeConfiguration<FeedPendingEntity>
{
    public void Configure(EntityTypeBuilder<FeedPendingEntity> e)
    {
        e.ToTable("feed_pending");
        e.HasKey(p => new { p.FeedAccountId, p.Place });
        e.Property(p => p.FeedAccountId).HasColumnName("feed_account_id");
        e.Property(p => p.Place).HasColumnName("place");
        e.Property(p => p.FeedId).HasColumnName("feed_id").HasMaxLength(FeedIds.Max);
        e.Property(p => p.Date).HasColumnName("date");
        e.Property(p => p.AmountCents).HasColumnName("amount_cents");
        e.Property(p => p.Description).HasColumnName("description").HasMaxLength(TransactionEntity.DescriptionMax);
        e.HasOne<FeedAccountEntity>().WithMany().HasForeignKey(p => p.FeedAccountId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FeedTurnConfiguration : IEntityTypeConfiguration<FeedTurnEntity>
{
    public void Configure(EntityTypeBuilder<FeedTurnEntity> e)
    {
        e.ToTable("feed_turns");
        e.HasKey(t => t.ConnectionId);
        e.Property(t => t.ConnectionId).HasColumnName("connection_id").ValueGeneratedNever();
        e.Property(t => t.DueAt).HasColumnName("due_at");
        e.Property(t => t.ClaimedBy).HasColumnName("claimed_by");
        e.Property(t => t.ClaimedUntil).HasColumnName("claimed_until");
        e.Property(t => t.Failures).HasColumnName("failures");
        e.HasOne<FeedConnectionEntity>().WithOne().HasForeignKey<FeedTurnEntity>(t => t.ConnectionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FeedPaceConfiguration : IEntityTypeConfiguration<FeedPaceEntity>
{
    public void Configure(EntityTypeBuilder<FeedPaceEntity> e)
    {
        e.ToTable("feed_paces");
        e.HasKey(p => p.LimitedBy);
        e.Property(p => p.LimitedBy).HasColumnName("limited_by").HasMaxLength(64);
        e.Property(p => p.NextCallAt).HasColumnName("next_call_at");
    }
}
