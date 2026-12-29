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

public enum BowelsType
{
    Wet,
    Dry
}