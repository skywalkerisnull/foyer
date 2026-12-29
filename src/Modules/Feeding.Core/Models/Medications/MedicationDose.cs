namespace Feeding.Models.Medications;

public class MedicationDose : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }
    public int MedicineId { get; set; }
    public Medicine Medicine { get; set; } = null!;

    /// <summary>UTC timestamp the dose was administered.</summary>
    public DateTime AdministeredAt { get; set; }

    public string? Notes { get; set; }

    /// <inheritdoc cref="IMadeOnce.ClientId"/>
    public Guid? ClientId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
}
