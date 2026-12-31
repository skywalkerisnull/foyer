namespace Feeding.Models.Solids;

public class SolidFoodLog : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }

    /// <summary>Made by whoever records it, before sending. Null for anything today's app recorded.</summary>
    public Guid? ClientId { get; set; }
    public int FoodId { get; set; }

    /// <summary>The calendar date the food was given.</summary>
    public DateOnly LogDate { get; set; }

    /// <summary>UTC timestamp of when the user pressed the checkbox (audit trail).</summary>
    public DateTime LoggedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Inferred from time-of-day or explicitly set via long-press/context menu.</summary>
    public MealType? MealType { get; set; }

    public string? Notes { get; set; }

    /// <summary>
    /// When this log was created as part of a MealLog expansion, this points back
    /// to that MealLog so the per-component logs can be soft-deleted together with
    /// their parent meal and so the timeline can collapse them under a "MEAL" pill.
    /// Null when the food was logged on its own.
    /// </summary>
    public int? MealLogId { get; set; }

    /// <summary>The feed of other milk this is: it's counted as the food, and listed as the feed. Null for food that was logged.</summary>
    public int? OfFeedId { get; set; }
    public FeedingEntry? OfFeed { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation
    public SolidFood Food { get; set; } = null!;
    public MealLog? MealLog { get; set; }
}
