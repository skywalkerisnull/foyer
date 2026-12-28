namespace Potager.Data;

public sealed class BedEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public short Kind { get; set; }
    public string Size { get; set; } = "";
    public short Sun { get; set; }
    public string Note { get; set; } = "";
    public short? WaterEveryDays { get; set; }
    public short? FeedEveryWeeks { get; set; }
    /// <summary>The day at home it was added: a tree has been looked after since then.</summary>
    public DateOnly AddedOn { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PlantEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public bool Chosen { get; set; }
    public short Start { get; set; }
    public short? SowFrom { get; set; }
    public short? SowTo { get; set; }
    public short? DaysFrom { get; set; }
    public short? DaysTo { get; set; }
    public short? SpacingFromCm { get; set; }
    public short? SpacingToCm { get; set; }
    public string Note { get; set; } = "";
    public string Source { get; set; } = "";
    /// <summary>What this part last wrote about it in Mise's pantry, so what someone else wrote is known from it.</summary>
    public string PantryNote { get; set; } = "";
    /// <summary>How long its seed keeps, in years.</summary>
    public short? SeedKeepsYears { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PlantingEntity
{
    public Guid Id { get; set; }
    public Guid PlantId { get; set; }
    public PlantEntity Plant { get; set; } = null!;
    /// <summary>Null once its bed has been removed.</summary>
    public Guid? BedId { get; set; }
    public BedEntity? Bed { get; set; }
    public DateOnly StartedOn { get; set; }
    public short Start { get; set; }
    public DateOnly? ReadyOn { get; set; }
    public DateOnly? FinishedOn { get; set; }
    public short Outcome { get; set; }
    /// <summary>Null for seedlings, and once its packet has been removed.</summary>
    public Guid? PacketId { get; set; }
    public SeedPacketEntity? Packet { get; set; }
    public string Variety { get; set; } = "";
    public short CameUp { get; set; }
    public int? SeedsUsed { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SeedPacketEntity
{
    public Guid Id { get; set; }
    public Guid PlantId { get; set; }
    public PlantEntity Plant { get; set; } = null!;
    public string Variety { get; set; } = "";
    public short Origin { get; set; }
    public string Supplier { get; set; } = "";
    public DateOnly? PackedOn { get; set; }
    public DateOnly? UseBy { get; set; }
    public short AmountLeft { get; set; }
    public int? SeedsLeft { get; set; }
    public string KeptIn { get; set; } = "";
    public short? DepthMm { get; set; }
    public short? SpacingCm { get; set; }
    public short? RowSpacingCm { get; set; }
    public short? DaysFrom { get; set; }
    public short? DaysTo { get; set; }
    public Guid? SavedFrom { get; set; }
    public PlantingEntity? Source { get; set; }
    public string Note { get; set; } = "";
    public Guid? AddedBy { get; set; }
    public HomePerson? Person { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One job ticked off on one day.</summary>
public sealed class JobTickEntity
{
    public short Kind { get; set; }
    /// <summary>The bed, plant or planting, by its kind.</summary>
    public Guid About { get; set; }
    public DateOnly DoneOn { get; set; }
    public Guid? DoneBy { get; set; }
    public HomePerson? Person { get; set; }
}

public sealed class HarvestEntity
{
    public Guid Id { get; set; }
    public Guid PlantId { get; set; }
    public PlantEntity Plant { get; set; } = null!;
    public Guid? PlantingId { get; set; }
    public PlantingEntity? Planting { get; set; }
    public DateOnly PickedOn { get; set; }
    public decimal Amount { get; set; }
    public short Unit { get; set; }
    public string Note { get; set; } = "";
    public Guid? PickedBy { get; set; }
    public HomePerson? Person { get; set; }
    /// <summary>Someone asked for it to go in Mise's pantry.</summary>
    public bool PantryWanted { get; set; }
    public DateTimeOffset? InPantryAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>A row of <c>home.people</c>, which any part may point at. Only read, and only what's here.</summary>
public sealed class HomePerson
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string? Subject { get; set; }
}
