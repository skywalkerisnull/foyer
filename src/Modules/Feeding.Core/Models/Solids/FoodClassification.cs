namespace Feeding.Models.Solids;

public class FoodClassification
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Colour { get; set; } // hex or MudBlazor colour name for badge display

    /// <summary>
    /// How often (in days) foods in this classification should be given.
    /// Null = no frequency requirement for this classification.
    /// 0 = introduce once only.
    /// </summary>
    public int? DefaultFrequencyDays { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation
    public ICollection<SolidFood> Foods { get; set; } = new List<SolidFood>();
}
