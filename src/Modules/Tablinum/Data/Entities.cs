using Tablinum.Upkeep;

namespace Tablinum.Data;

public sealed class ThingEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Place { get; set; } = "";
    /// <summary>As ThingKind in the API.</summary>
    public short Kind { get; set; }
    public string Make { get; set; } = "";
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public DateOnly? BoughtOn { get; set; }
    public string BoughtFrom { get; set; } = "";
    public DateOnly? WarrantyUntil { get; set; }
    public string Notes { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>One more with every change, so an old page can't undo one. So on the others that have it.</summary>
    public int Revision { get; set; }
    public List<PaperEntity> Papers { get; } = [];
    public List<JobEntity> Jobs { get; } = [];
}

public sealed class PaperEntity
{
    public Guid Id { get; set; }
    public Guid ThingId { get; set; }
    public ThingEntity Thing { get; set; } = null!;
    /// <summary>As PaperKind in the API.</summary>
    public short Kind { get; set; }
    public string Name { get; set; } = "";
    public string ContentType { get; set; } = "";
    public int SizeBytes { get; set; }
    /// <summary>To tell the same file sent twice.</summary>
    public byte[]? Sha256 { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

public sealed class PaperFileEntity
{
    public Guid PaperId { get; set; }
    public byte[] Content { get; set; } = [];
}

public sealed class JobEntity
{
    public Guid Id { get; set; }
    public Guid ThingId { get; set; }
    public ThingEntity Thing { get; set; } = null!;
    public string Name { get; set; } = "";
    public int? EveryWeeks { get; set; }
    public int? EveryMonths { get; set; }
    public short? YearMonth { get; set; }
    public short? YearDay { get; set; }
    public List<string> Steps { get; set; } = [];
    public int Minutes { get; set; }
    public string Tools { get; set; } = "";
    public int ManualPage { get; set; }
    /// <summary>In <c>home.people</c>; null for anyone.</summary>
    public Guid? PersonId { get; set; }
    public DateOnly NextDue { get; set; }
    /// <summary>Somebody said when, rather than the schedule.</summary>
    public bool DueChosen { get; set; }
    public DateOnly? LastDone { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
    /// <summary>One more each time it's finished: its dates can stay as they were.</summary>
    public int Round { get; set; }
    public List<JobUseEntity> Uses { get; } = [];
    public List<WorkEntity> Work { get; } = [];

    public Rhythm Rhythm
    {
        get => EveryWeeks is { } w ? new Rhythm.Weeks(w) : EveryMonths is { } m ? new Rhythm.Months(m) : new Rhythm.Yearly(YearMonth!.Value, YearDay!.Value);
        set => (EveryWeeks, EveryMonths, YearMonth, YearDay) = value switch
        {
            Rhythm.Weeks w => (w.Count, null, null, null),
            Rhythm.Months m => (null, m.Count, null, null),
            Rhythm.Yearly y => ((int?)null, (int?)null, (short?)y.Month, (short?)y.Day),
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
    }
}

public sealed class JobUseEntity
{
    public Guid JobId { get; set; }
    public JobEntity Job { get; set; } = null!;
    public Guid ConsumableId { get; set; }
    public ConsumableEntity Consumable { get; set; } = null!;
    public int Amount { get; set; }
}

public sealed class ConsumableEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Size { get; set; } = "";
    /// <summary>The name and size as compared.</summary>
    public string NameKey { get; set; } = "";
    public int Remaining { get; set; }
    public string Note { get; set; } = "";
    public int Revision { get; set; }
    public List<JobUseEntity> Uses { get; } = [];
}

/// <summary>Something bought, by the id its form had, so a button pressed twice adds it once.</summary>
public sealed class PurchaseEntity
{
    public Guid Id { get; set; }
    public Guid ConsumableId { get; set; }
    public int Amount { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class WorkEntity
{
    public Guid Id { get; set; }
    public Guid ThingId { get; set; }
    public ThingEntity Thing { get; set; } = null!;
    public Guid? JobId { get; set; }
    public string What { get; set; } = "";
    public DateOnly DoneOn { get; set; }
    /// <summary>In <c>home.people</c>. The name stays when they go.</summary>
    public Guid? PersonId { get; set; }
    public string PersonName { get; set; } = "";
    public Guid? TradeId { get; set; }
    public string TradeName { get; set; } = "";
    public string Note { get; set; } = "";
    public int CostCents { get; set; }
    /// <summary>Who may take it back, in <c>home.people</c>.</summary>
    public Guid? RecordedBy { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    /// <summary>For a job: when it was due and last done before this, and when this made it due, to take it back.</summary>
    public DateOnly? DueBefore { get; set; }
    public bool DueChosenBefore { get; set; }
    public DateOnly? DoneBefore { get; set; }
    public DateOnly? DueAfter { get; set; }
    public List<WorkUseEntity> Uses { get; } = [];
}

/// <summary>What finishing a job took, which can be less than it uses when there weren't enough.</summary>
public sealed class WorkUseEntity
{
    public Guid WorkId { get; set; }
    public Guid ConsumableId { get; set; }
    public int Amount { get; set; }
}

public sealed class TradeEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Does { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Note { get; set; } = "";
    public int Revision { get; set; }
    public List<WorkEntity> Work { get; } = [];
}
