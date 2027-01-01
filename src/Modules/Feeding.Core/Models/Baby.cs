namespace Feeding.Models;

/// <summary>A record that is one child's. Its filter and its stamp are in <see cref="Data.FeedingContext"/>.</summary>
public interface IOfABaby
{
    int BabyId { get; set; }
}

/// <summary>A child. It needs no sign-in, so it's nobody in Foyer's list of people.</summary>
public class Baby : IMadeOnce
{
    public int Id { get; set; }
    public Guid? ClientId { get; set; }
    public string Name { get; set; } = "";
    public DateOnly? BirthDate { get; set; }
    /// <summary>"male", "female", "other" or "unspecified".</summary>
    public string Sex { get; set; } = "unspecified";
    public decimal? BirthWeightGrams { get; set; }
    public decimal? BirthLengthCm { get; set; }
    /// <summary>Allergies, conditions and notes.</summary>
    public string Notes { get; set; } = "";
    /// <summary>The food of the other milk this child is usually given. Null until it's chosen.</summary>
    public int? UsualMilkFoodId { get; set; }
    /// <summary>The name of the colour chosen for them. Null until one is: they have the first nobody else does (<c>ChildColours</c>).</summary>
    public string? Colour { get; set; }
    public int SortOrder { get; set; }
    /// <summary>Not offered any more, but every record is kept and can be read.</summary>
    public bool PutAway { get; set; }
    /// <summary>How this child's formula is worked out: <see cref="Services.FormulaSettings"/> as JSON.</summary>
    public string? FormulaSettings { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>Null until it's first changed.</summary>
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
}
