namespace Feeding.Models.Solids;

public enum ReactionSeverity
{
    Mild,
    Moderate,
    Reaction
}

public static class ReactionSeverities
{
    /// <summary>As people say it: the worst is kept under a name that doesn't say so.</summary>
    public static string InWords(this ReactionSeverity severity) => severity == ReactionSeverity.Reaction ? "Severe" : severity.ToString();
}

public class FoodReaction : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }

    /// <summary>Made by whoever records it, before sending. Null for anything today's app recorded.</summary>
    public Guid? ClientId { get; set; }

    /// <summary>The date the reaction occurred (may differ from when it was recorded).</summary>
    public DateOnly ReactionDate { get; set; }

    /// <summary>Description of what was observed.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Free-text notes on suspected cause or context.</summary>
    public string? SuspectedCause { get; set; }

    /// <summary>Severity of the reaction. Drives the badge colour on Reactions screen + DetailSheet.</summary>
    public ReactionSeverity Severity { get; set; } = ReactionSeverity.Mild;

    /// <summary>UTC timestamp of when the reaction was recorded in the app.</summary>
    public DateTime ObservedAt { get; set; } = DateTime.UtcNow;

    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation — many reactions can implicate many foods
    public ICollection<SolidFood> SuspectedFoods { get; set; } = new List<SolidFood>();
}
