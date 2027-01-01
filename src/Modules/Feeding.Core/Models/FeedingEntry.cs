using System.ComponentModel.DataAnnotations;

namespace Feeding.Models;

public class FeedingEntry : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }
    
    [Required]
    public DateTime DateTime { get; set; } = DateTime.UtcNow;
    
    // Multiple feeding methods can be selected
    public bool IsBF { get; set; } = false; // Breastfed
    public bool IsEBM { get; set; } = false; // Expressed Breast Milk
    public bool IsIF { get; set; } = false; // Infant Formula
    
    /// <summary>A milk that isn't breast milk or formula: the food it is. Having it is having that food, so it has a <see cref="Solids.SolidFoodLog"/> of its own, kept by <see cref="Data.FeedingContext"/>.</summary>
    public int? OtherMilkFoodId { get; set; }

    public int? OtherMilkMl { get; set; }

    /// <summary>The day it was where the family is, for the food's record. Not stored.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateOnly? MilkDay { get; set; }

    /// <summary>What the other milk's food is called, where it's been looked up. Not stored.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? MilkName { get; set; }

    public string? SuckingCode { get; set; }
    
    // Breast feeding duration in minutes
    public int? BFDurationMinutes { get; set; }
    
    public string? AmountFormula { get; set; }
    
    public string? AmountEBM { get; set; } // New field for EBM amount in mL
    
    // Vitamin D administration tracking
    public bool VitaminDAdministered { get; set; } = false;
    
    public NappiesType? WetNappies { get; set; }
    
    public NappiesType? DirtyNappies { get; set; }
    
    public string? NappiesColour { get; set; }
    
    public BowelsType? Bowels { get; set; }
    
    public string? ClinicalComments { get; set; }
    
    /// <inheritdoc cref="IMadeOnce.ClientId"/>
    public Guid? ClientId { get; set; }

    // Audit fields
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }
    
    // Helper properties for display
    public string FeedingMethodsDisplay 
    {
        get
        {
            var methods = new List<string>();
            if (IsBF) methods.Add("BF");
            if (IsEBM) methods.Add("EBM");
            if (IsIF) methods.Add("IF");
            return string.Join(", ", methods);
        }
    }
    
    // Only BF (breast feeding) requires sucking codes, not EBM (expressed milk bottle feeding)
    public bool RequiresSuckingCode => IsBF;
}

public enum NappiesType
{
    S, // Small
    M, // Medium  
    L  // Large
}

public static class NappySizes
{
    /// <summary>
    /// Wet or dirty, and nobody said how much. It has no name in <see cref="NappiesType"/> on purpose: the column keeps it as "3", which a build from before this reads without failing, where a name it
    /// didn't know would throw. Never a size: whatever says sizes asks for this first.
    /// </summary>
    public const NappiesType NotSaid = (NappiesType)3;
}

public enum BowelsType
{
    Wet,
    Dry
}