using System.ComponentModel.DataAnnotations;

namespace Feeding.Models.Events;

/// <summary>
/// A generic, free-form event that doesn't fit the structured trackers —
/// developmental firsts (first crawl, first word), an injury, an illness, a
/// vaccination/appointment, or any moment worth recalling later. Soft-deleted.
/// </summary>
public class BabyEvent : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }

    /// <inheritdoc cref="IMadeOnce.ClientId"/>
    public Guid? ClientId { get; set; }

    /// <summary>When the event happened (UTC, <c>timestamp with time zone</c>).</summary>
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;

    public EventCategory Category { get; set; } = EventCategory.Milestone;

    /// <summary>Short headline, e.g. "First crawl", "Fell off the couch", "6-month vaccines".</summary>
    [MaxLength(160)]
    public string Title { get; set; } = string.Empty;

    /// <summary>Optional longer description / context.</summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    // Audit + soft-delete (mirrors the other entities).
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
}

/// <summary>Broad bucket for filtering + per-type icon/colour. Stored as a string.</summary>
public enum EventCategory
{
    /// <summary>Developmental firsts / achievements (first crawl, first word, rolled over).</summary>
    Milestone,

    /// <summary>Injury, illness, rash, fall — a health concern or incident.</summary>
    Health,

    /// <summary>Vaccination/shot, GP or specialist visit, appointment, procedure.</summary>
    Medical,

    /// <summary>Anything else worth recording.</summary>
    Other,
}
