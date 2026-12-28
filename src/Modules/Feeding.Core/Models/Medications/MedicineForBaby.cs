namespace Feeding.Models.Medications;

/// <summary>Whether a child has a medicine, and any limits and notes of their own. With none of these, nobody has said, and it isn't offered for them.</summary>
public class MedicineForBaby : IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }
    public int MedicineId { get; set; }
    public Medicine Medicine { get; set; } = null!;

    /// <summary>False once it was stopped.</summary>
    public bool Given { get; set; }

    /// <summary>Theirs alone, where a doctor said so. Null, the medicine's.</summary>
    public int? IntervalHours { get; set; }

    /// <summary>With <see cref="PeriodHours"/>: both or neither.</summary>
    public int? MaxDosesPerPeriod { get; set; }
    public int? PeriodHours { get; set; }
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>When a medicine may be given again: the child's own where they have them, and the medicine's where not.</summary>
public readonly record struct MedicineLimits(int IntervalHours, int? MaxDosesPerPeriod, int? PeriodHours)
{
    public static MedicineLimits Of(Medicine medicine, MedicineForBaby? theirs)
    {
        // The most and its period go together: one of the child's with one of the medicine's is a limit nobody gave.
        var (most, period) = theirs is { MaxDosesPerPeriod: not null, PeriodHours: not null } ? (theirs.MaxDosesPerPeriod, theirs.PeriodHours) : (medicine.MaxDosesPerPeriod, medicine.PeriodHours);
        return new(theirs?.IntervalHours ?? medicine.IntervalHours, most, period);
    }
}
