using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prospera.Server.Recurring;

namespace Prospera.Server.Data;

/// <summary>
/// That someone was told a bill is coming up, so that they aren't told again. It's by Prospera's own person, whom Foyer's making two people one doesn't touch, and goes with them.
/// It says nothing of the bill but its id and its date.
/// </summary>
public sealed class BillReminderEntity
{
    public const int NoticeMax = 80;

    public Guid PersonId { get; set; }
    /// <summary>The item; for a bill nobody has added yet, the transaction that paid it last.</summary>
    public Guid What { get; set; }
    public DateOnly Due { get; set; }
    public BillTelling Telling { get; set; }
    /// <summary>What the notice was about to Foyer (<see cref="Foyer.Notice.About"/>), to take it back by. Several bills can be in one.</summary>
    public required string Notice { get; set; }
    /// <summary>Paid, skipped, ended, set aside or past: no reason any more to have the notice.</summary>
    public bool Over { get; set; }
    /// <summary>How many times it was taken back and told again, which makes it another time round to Foyer: a skip that was undone, or a payment that was another bill's.</summary>
    public int Again { get; set; }
    /// <summary>When it was handed to Foyer. Null from when it's written down until then: should Prospera stop between the two, the next round hands over the same one.</summary>
    public DateTimeOffset? At { get; set; }
}

internal sealed class BillReminderConfiguration : IEntityTypeConfiguration<BillReminderEntity>
{
    public void Configure(EntityTypeBuilder<BillReminderEntity> e)
    {
        e.ToTable("bill_reminders");
        e.HasKey(r => new { r.PersonId, r.What, r.Due, r.Telling });
        e.Property(r => r.PersonId).HasColumnName("person_id");
        e.Property(r => r.What).HasColumnName("what");
        e.Property(r => r.Due).HasColumnName("due");
        e.Property(r => r.Telling).HasColumnName("telling").HasConversion<string>().HasMaxLength(10);
        e.Property(r => r.Notice).HasColumnName("notice").HasMaxLength(BillReminderEntity.NoticeMax);
        e.Property(r => r.Over).HasColumnName("over");
        e.Property(r => r.Again).HasColumnName("again");
        e.Property(r => r.At).HasColumnName("at");
        e.HasOne<PersonEntity>().WithMany().HasForeignKey(r => r.PersonId).OnDelete(DeleteBehavior.Cascade);
    }
}
