namespace Feeding.Models.Medications;

/// <summary>The household's: its name, its usual limits and its notes. Whether a child is given it is that child's.</summary>
public class Medicine : IMadeOnce
{
    public int Id { get; set; }

    /// <inheritdoc cref="IMadeOnce.ClientId"/>
    public Guid? ClientId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>Minimum hours between doses (e.g. 4 for Panadol).</summary>
    public int IntervalHours { get; set; }

    /// <summary>Maximum doses allowed inside <see cref="PeriodHours"/>. Null = no cap.</summary>
    public int? MaxDosesPerPeriod { get; set; }

    /// <summary>Rolling window the max applies to, in hours (e.g. 24 for daily, 168 for weekly).</summary>
    public int? PeriodHours { get; set; }

    public string? Notes { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public ICollection<MedicineForBaby> ForBabies { get; set; } = new List<MedicineForBaby>();
    public ICollection<MedicationDose> Doses { get; set; } = new List<MedicationDose>();
}
