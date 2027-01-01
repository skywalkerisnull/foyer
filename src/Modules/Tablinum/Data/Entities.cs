using Tablinum.Upkeep;

namespace Tablinum.Data;

/// <summary>What stays with a house when the household moves (Foyer's ADR-0027). It's hidden from everything that doesn't ask for it, and isn't deleted.</summary>
public interface IMayBeLeft
{
    /// <summary>The move it was left at, in <c>home.moves</c>. Null for what they have now.</summary>
    Guid? LeftWith { get; set; }
}

/// <summary>A round that went on without the thing it was first for, at a move, to put back if that's taken back.</summary>
public sealed class RoundBeforeMoveEntity
{
    public Guid MoveId { get; set; }
    public Guid JobId { get; set; }
    public Guid ThingId { get; set; }
}

public sealed class ThingEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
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
    public List<RoomEntity> Rooms { get; } = [];
}

public sealed class PaperEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
    /// <summary>Null for one about work that was done to no thing.</summary>
    public Guid? ThingId { get; set; }
    public ThingEntity? Thing { get; set; }
    /// <summary>What was done that it's about. Taken back, the paper stays.</summary>
    public Guid? WorkId { get; set; }
    public WorkEntity? Work { get; set; }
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

public sealed class JobEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
    /// <summary>Null for a place, or for the whole house when there's no place either.</summary>
    public Guid? ThingId { get; set; }
    public ThingEntity? Thing { get; set; }
    /// <summary>Its own: where it is when there's no thing, or the room it's for.</summary>
    public string Place { get; set; } = "";
    /// <summary>The room that made it.</summary>
    public Guid? RoomId { get; set; }
    /// <summary>That room's battery is low: finishing it is changing it.</summary>
    public bool ForBattery { get; set; }
    public string Name { get; set; } = "";
    /// <summary>To be done one time. With nothing due any more, it has been.</summary>
    public bool Once { get; set; }
    /// <summary>Never due: done when somebody sees it's wanted.</summary>
    public bool WhenNeeded { get; set; }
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
    /// <summary>Null when nothing is due: see <see cref="Once"/> and <see cref="WhenNeeded"/>.</summary>
    public DateOnly? NextDue { get; set; }
    /// <summary>What made it due then.</summary>
    public DueBy DueBy { get; set; }
    public DateOnly? LastDone { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
    /// <summary>One more each time it's finished: its dates can stay as they were.</summary>
    public int Round { get; set; }
    public List<JobUseEntity> Uses { get; } = [];
    public List<WorkEntity> Work { get; } = [];
    public List<BookingEntity> Bookings { get; } = [];
    /// <summary>The other things its round covers.</summary>
    public List<JobThingEntity> Also { get; } = [];

    /// <summary>The one that's still to come, of those that were read.</summary>
    public BookingEntity? Booking => Bookings.FirstOrDefault(b => b.WorkId is null);
    /// <summary>The day it's on: booked, it's only on that day.</summary>
    public DateOnly? Day => Booking?.On ?? NextDue;
    public bool IsOver => Once && NextDue is null;
    /// <summary>Whether it goes to all its things' rooms, when they have any. One with a thing and a place of its own is for that room alone.</summary>
    public bool IsRound => ThingId is not null && Place.Length == 0;

    public Rhythm Rhythm
    {
        get => Once ? new Rhythm.Once() : WhenNeeded ? new Rhythm.WhenNeeded() : EveryWeeks is { } w ? new Rhythm.Weeks(w) : EveryMonths is { } m ? new Rhythm.Months(m) : new Rhythm.Yearly(YearMonth!.Value, YearDay!.Value);
        set
        {
            (Once, WhenNeeded) = (value is Rhythm.Once, value is Rhythm.WhenNeeded);
            (EveryWeeks, EveryMonths, YearMonth, YearDay) = value switch
            {
                Rhythm.Weeks w => (w.Count, null, null, null),
                Rhythm.Months m => (null, m.Count, null, null),
                Rhythm.Yearly y => ((int?)null, (int?)null, (short?)y.Month, (short?)y.Day),
                _ => (null, null, null, null),
            };
        }
    }
}

/// <summary>Somebody coming to do a job. Once it's done it stays with the record, so taking that back brings it back too.</summary>
public sealed class BookingEntity
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public JobEntity Job { get; set; } = null!;
    /// <summary>The record of its being done; null while it's still to come.</summary>
    public Guid? WorkId { get; set; }
    public DateOnly On { get; set; }
    public TimeOnly? From { get; set; }
    public TimeOnly? Until { get; set; }
    public Guid? TradeId { get; set; }
    public TradeEntity? Trade { get; set; }
    public string Note { get; set; } = "";
    public int CostCents { get; set; }
}

/// <summary>Another thing a job's round covers.</summary>
public sealed class JobThingEntity
{
    public Guid JobId { get; set; }
    public JobEntity Job { get; set; } = null!;
    public Guid ThingId { get; set; }
    public ThingEntity Thing { get; set; } = null!;
}

/// <summary>One of several alike: where it is, and its battery.</summary>
public sealed class RoomEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
    public Guid ThingId { get; set; }
    public ThingEntity Thing { get; set; } = null!;
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    public Guid? BatteryId { get; set; }
    public ConsumableEntity? Battery { get; set; }
    public int BatteryCount { get; set; }
    /// <summary>The order they were added in.</summary>
    public int Position { get; set; }
    public int Revision { get; set; }
    public List<BatteryChangeEntity> Changes { get; } = [];
}

/// <summary>What was said of a room on a round: kept as it's said, and with the record once the round is finished.</summary>
public sealed class RoomCheckEntity
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public Guid RoomId { get; set; }
    /// <summary>Null while the round is going.</summary>
    public Guid? WorkId { get; set; }
    /// <summary>As RoomResult in the API.</summary>
    public short Result { get; set; }
    public string Note { get; set; } = "";
    /// <summary>The job it made, for what the room needs.</summary>
    public Guid? MadeJobId { get; set; }
}

/// <summary>A room's battery was changed, or was known to have been.</summary>
public sealed class BatteryChangeEntity
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public RoomEntity Room { get; set; } = null!;
    public DateOnly On { get; set; }
    /// <summary>The job it was done by: taken back, so is this.</summary>
    public Guid? WorkId { get; set; }
    /// <summary>The round it was said on.</summary>
    public Guid? CheckId { get; set; }
    /// <summary>What it took off a consumable on a round, to put back.</summary>
    public Guid? ConsumableId { get; set; }
    public int Took { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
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
    /// <summary>The rooms whose battery it is.</summary>
    public List<RoomEntity> Rooms { get; } = [];
}

/// <summary>Something bought, by the id its form had, so a button pressed twice adds it once.</summary>
public sealed class PurchaseEntity
{
    public Guid Id { get; set; }
    public Guid ConsumableId { get; set; }
    public int Amount { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class WorkEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
    /// <summary>Null when it wasn't to a thing.</summary>
    public Guid? ThingId { get; set; }
    public ThingEntity? Thing { get; set; }
    /// <summary>As the job's own place.</summary>
    public string Place { get; set; } = "";
    /// <summary>For a round: how many rooms were looked at, and those that weren't, by name as they were then.</summary>
    public int RoomsChecked { get; set; }
    public List<string> RoomsLeft { get; set; } = [];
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
    public DueBy DueByBefore { get; set; }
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

public sealed class TradeEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
    public string Name { get; set; } = "";
    public string Does { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Note { get; set; } = "";
    public int Revision { get; set; }
    public List<WorkEntity> Work { get; } = [];
}
