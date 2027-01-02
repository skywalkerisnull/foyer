namespace Potager.Data;

/// <summary>What stays with a garden when the household moves (Foyer's ADR-0027). It's hidden from everything that doesn't ask for it, and isn't deleted.</summary>
public interface IMayBeLeft
{
    /// <summary>The move it was left at, in <c>home.moves</c>. Null for what they have now.</summary>
    Guid? LeftWith { get; set; }
}

/// <summary>A bed that came at a move, as it was in the old garden.</summary>
public sealed class BedBeforeMoveEntity
{
    public Guid MoveId { get; set; }
    public Guid BedId { get; set; }
    public Guid? AreaId { get; set; }
    public int? XCm { get; set; }
    public int? YCm { get; set; }
    public short? TurnDeg { get; set; }
    public decimal WaterFactor { get; set; }
    /// <summary>The bed's revision that the move made. Changed since, and it stays as they have it.</summary>
    public DateTimeOffset MadeRevision { get; set; }
}

/// <summary>What was planted in a bed, or climbing something, that stayed. Like one whose bed has been removed, it's without it now; here is which it was.</summary>
public sealed class PlantingBeforeMoveEntity
{
    public Guid MoveId { get; set; }
    public Guid PlantingId { get; set; }
    public Guid? BedId { get; set; }
    public Guid? SupportId { get; set; }
    /// <summary>It was still growing, and the move ended it that day.</summary>
    public DateOnly? EndedOn { get; set; }
}

/// <summary>A plant whose months were changed for the new climate, with what they were.</summary>
public sealed class MonthsBeforeMoveEntity
{
    public Guid MoveId { get; set; }
    public Guid PlantId { get; set; }
    public short? SowFrom { get; set; }
    public short? SowTo { get; set; }
    public short? MonthsFor { get; set; }
    public string Source { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTimeOffset MadeRevision { get; set; }
}

public sealed class BedEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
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
    public short Shape { get; set; } = 1;
    /// <summary>Null when nobody has measured it.</summary>
    public int? WidthCm { get; set; }
    public int? LengthCm { get; set; }
    /// <summary>The area whose map it's on, and its centre there. Null when it isn't on one.</summary>
    public Guid? AreaId { get; set; }
    public int? XCm { get; set; }
    public int? YCm { get; set; }
    public short? TurnDeg { get; set; }
    /// <summary>What it holds underneath. Null when it isn't a wicking box.</summary>
    public short? ReservoirLitres { get; set; }
    /// <summary>Shows how full it is.</summary>
    public bool HasFloat { get; set; }
    public decimal WaterFactor { get; set; } = (decimal)Rules.Reservoir.StartingFactor;
    public DateTimeOffset UpdatedAt { get; set; }

    public BedPlace Place
    {
        get => new(Shape, WidthCm, LengthCm, AreaId, XCm, YCm, TurnDeg);
        set => (Shape, WidthCm, LengthCm, AreaId, XCm, YCm, TurnDeg) = value;
    }
}

/// <summary>A time a wicking box was filled.</summary>
public sealed class FillEntity
{
    public Guid Id { get; set; }
    public Guid BedId { get; set; }
    public BedEntity? Bed { get; set; }
    public DateTimeOffset FilledAt { get; set; }
    public short Found { get; set; }
    /// <summary>Its float was read and nothing was added.</summary>
    public bool OnlyLooked { get; set; }
    public decimal FactorBefore { get; set; }
    public decimal FactorAfter { get; set; }
    /// <summary>What the estimate had left just before.</summary>
    public decimal? ExpectedLeft { get; set; }
    public Guid? FilledBy { get; set; }
    /// <summary>Wicking boxes were turned off for some of the time since. It was watered by hand then, if at all, so nothing is learned from what's found next.</summary>
    public bool Unwatched { get; set; }
    /// <summary>When it was first seen to need filling after this, and when it was first probably empty. They stay put while the estimate wavers a little, so what someone cleared isn't back each time.</summary>
    public DateTimeOffset? LowFrom { get; set; }
    public DateTimeOffset? EmptyFrom { get; set; }
}

/// <summary>Someone was told that a box needs filling, since it was last filled.</summary>
public sealed class FillNoticeEntity
{
    public Guid FillId { get; set; }
    /// <summary>Who was told. Null for a sign-in that's nobody's.</summary>
    public Guid? PersonId { get; set; }
    /// <summary>The sign-in that was theirs, for the version before, which knows nothing of <see cref="PersonId"/>. Goes in step 14 of docs/design/homes-apart.md.</summary>
    public string Subject { get; set; } = "";
    /// <summary>That it's probably empty, rather than low.</summary>
    public bool Empty { get; set; }
}

/// <summary>That someone has been told that a plant can go in.</summary>
public sealed class SowNoticeEntity
{
    public Guid PlantId { get; set; }
    /// <summary>Who was told. Null for a sign-in that's nobody's.</summary>
    public Guid? PersonId { get; set; }
    /// <summary>The sign-in that was theirs, for the version before, which knows nothing of <see cref="PersonId"/>. Goes in step 14 of docs/design/homes-apart.md.</summary>
    public string Subject { get; set; } = "";
    /// <summary>When this run of its months began, or when it was time for the next lot.</summary>
    public DateOnly FromOn { get; set; }
    /// <summary>That these are its last weeks, rather than that it can go in.</summary>
    public bool LastWeeks { get; set; }
}

/// <summary>A night whose frost someone has been told of, and which may have to be taken back.</summary>
public sealed class FrostNightEntity
{
    public DateOnly Night { get; set; }
    /// <summary>Who was told. Null for a sign-in that's nobody's.</summary>
    public Guid? PersonId { get; set; }
    /// <summary>The sign-in that was theirs, for the version before, which knows nothing of <see cref="PersonId"/>. Goes in step 14 of docs/design/homes-apart.md.</summary>
    public string Subject { get; set; } = "";
    /// <summary>It's been taken back.</summary>
    public bool CalledOff { get; set; }
    /// <summary>It came back into the forecast, and they've been told of it a second time. There's no third.</summary>
    public bool Again { get; set; }
}

/// <summary>What a change to the map changes about a bed.</summary>
public sealed record BedPlace(short Shape, int? WidthCm, int? LengthCm, Guid? AreaId, int? XCm, int? YCm, short? TurnDeg);

/// <summary>A part of the garden with a map of its own. What's true of all of it (shade, a frost pocket, under cover) belongs here when it comes.</summary>
public sealed class AreaEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public int WidthCm { get; set; }
    public int LengthCm { get; set; }
    public short NorthDeg { get; set; }
    /// <summary>They're shown in the order they were made.</summary>
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Something to climb: on a bed, along one of its own sides, or standing by itself between two points of an area.</summary>
public sealed class SupportEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public Guid? LeftWith { get; set; }
    public string Name { get; set; } = "";
    public short Kind { get; set; }
    public Guid? BedId { get; set; }
    public BedEntity? Bed { get; set; }
    /// <summary>The bed's side, <see cref="Rules.Side"/>, before it's turned.</summary>
    public short? Side { get; set; }
    public Guid? AreaId { get; set; }
    public int? X1Cm { get; set; }
    public int? Y1Cm { get; set; }
    public int? X2Cm { get; set; }
    public int? Y2Cm { get; set; }
    public short HeightCm { get; set; }
    public bool BlocksSun { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A change someone made to the map in the last day, and how the bed was before it.</summary>
public sealed class MapMoveEntity
{
    public Guid Id { get; set; }
    public Guid BedId { get; set; }
    public BedEntity? Bed { get; set; }
    public Guid MovedBy { get; set; }
    public DateTimeOffset MovedAt { get; set; }
    /// <summary>The bed was made by it.</summary>
    public bool Added { get; set; }
    public short Shape { get; set; }
    public int? WidthCm { get; set; }
    public int? LengthCm { get; set; }
    public Guid? AreaId { get; set; }
    public int? XCm { get; set; }
    public int? YCm { get; set; }
    public short? TurnDeg { get; set; }
    /// <summary>The bed's revision that was changed, and the one this made. It can be undone only while the bed is still at that.</summary>
    public DateTimeOffset FromRevision { get; set; }
    public DateTimeOffset MadeRevision { get; set; }

    public BedPlace Before
    {
        get => new(Shape, WidthCm, LengthCm, AreaId, XCm, YCm, TurnDeg);
        set => (Shape, WidthCm, LengthCm, AreaId, XCm, YCm, TurnDeg) = value;
    }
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
    public short Family { get; set; }
    public short Frost { get; set; }
    public short? SowEveryDays { get; set; }
    public short? MinSoilC { get; set; }
    /// <summary>Null: nobody has said.</summary>
    public bool? Climbs { get; set; }
    public short? HeightCm { get; set; }
    /// <summary>Which of the starting plants it is, whatever it's called now; null for the family's own.</summary>
    public string? Key { get; set; }
    /// <summary>The climate its months are for; null once the family has changed them.</summary>
    public short? MonthsFor { get; set; }
    /// <summary>Its days to harvest are the ones it first came with, from before they were looked up again. Never once the family has changed them.</summary>
    public bool OldDays { get; set; }
    /// <summary>The same of its spacing.</summary>
    public bool OldSpacing { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A starting plant's days to harvest and spacing. Read from sources and never changed by the family: theirs are on the plant. Empty where there's no source.</summary>
public sealed class PlantFiguresEntity
{
    public string PlantKey { get; set; } = "";
    public short? DaysFrom { get; set; }
    public short? DaysTo { get; set; }
    public short? SpacingFromCm { get; set; }
    public short? SpacingToCm { get; set; }
    public string Source { get; set; } = "";
}

/// <summary>When a starting plant can be started in one climate. Read from sources and never changed by the family: theirs are on the plant.</summary>
public sealed class PlantMonthsEntity
{
    public string PlantKey { get; set; } = "";
    public short Climate { get; set; }
    public short SowFrom { get; set; }
    public short SowTo { get; set; }
    public string Source { get; set; } = "";
    /// <summary>What two months can't say: "Seedlings can go in until March."</summary>
    public string Note { get; set; } = "";
}

public sealed class PlantingEntity
{
    public Guid Id { get; set; }
    public Guid PlantId { get; set; }
    public PlantEntity Plant { get; set; } = null!;
    public List<PlantingMoveEntity> Moves { get; } = [];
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
    /// <summary>Its place in the bed, before that's turned: all four or none.</summary>
    public int? PlotXCm { get; set; }
    public int? PlotYCm { get; set; }
    public int? PlotWidthCm { get; set; }
    public int? PlotLengthCm { get; set; }
    public short Layout { get; set; }
    public short? SpacingCm { get; set; }
    public short? RowSpacingCm { get; set; }
    public int? Count { get; set; }
    public string Note { get; set; } = "";
    /// <summary>What it climbs. Null when that's nothing, or it's been removed.</summary>
    public Guid? SupportId { get; set; }
    public SupportEntity? Support { get; set; }
    /// <summary>In the ground before there was anything here to climb, so nothing is said of its having none.</summary>
    public bool BeforeSupports { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Rules.Plot? Plot
    {
        get => (PlotXCm, PlotYCm, PlotWidthCm, PlotLengthCm) is ({ } x, { } y, { } width, { } length) ? new(x, y, width, length) : null;
        set => (PlotXCm, PlotYCm, PlotWidthCm, PlotLengthCm) = (value?.X, value?.Y, value?.Width, value?.Length);
    }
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
}

public sealed class HarvestEntity
{
    public Guid Id { get; set; }
    public Guid PlantId { get; set; }
    public PlantEntity Plant { get; set; } = null!;
    public Guid? PlantingId { get; set; }
    public PlantingEntity? Planting { get; set; }
    /// <summary>The tree it's from, when nothing is recorded as planted at it.</summary>
    public Guid? TreeId { get; set; }
    public BedEntity? Tree { get; set; }
    public DateOnly PickedOn { get; set; }
    public decimal Amount { get; set; }
    public short Unit { get; set; }
    public string Note { get; set; } = "";
    public Guid? PickedBy { get; set; }
    /// <summary>Someone asked for it to go in Mise's pantry.</summary>
    public bool PantryWanted { get; set; }
    public DateTimeOffset? InPantryAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>A row of <c>home.people</c>, to point at with a foreign key. Who they are comes from <see cref="IPeople"/>.</summary>
public sealed class PersonRow
{
    public Guid Id { get; set; }
}

/// <summary>What the family sprays, as its label says. There's no column for an amount, a rate or a mix, and none is ever added.</summary>
public sealed class SprayProductEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public string UsedFor { get; set; } = "";
    public short? RainFreeHours { get; set; }
    public short? MaxC { get; set; }
    public bool BeeWarning { get; set; }
    /// <summary>Null when the label doesn't say, or nobody has. None is a figure like another.</summary>
    public short? WithholdingDays { get; set; }
    public short? ReapplyDays { get; set; }
    /// <summary>How long it says to keep children and pets off. Null when it doesn't say, or nobody has.</summary>
    public short? KeepOffHours { get; set; }
    public bool KeepOffUntilDry { get; set; }
    /// <summary>Removed, and kept for what was sprayed.</summary>
    public bool PutAway { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SprayEntity
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public SprayProductEntity Product { get; set; } = null!;
    public DateTimeOffset SprayedAt { get; set; }
    /// <summary>The label's on the day. Null until somebody knows.</summary>
    public short? WithholdingDays { get; set; }
    /// <summary>The product's, changed since, while nobody has said whether this one's were wrong too. Until then the longer is gone by.</summary>
    public short? AskedDays { get; set; }
    /// <summary>The same, when the product has none any more: its label is to be checked.</summary>
    public bool AskedToCheck { get; set; }
    /// <summary>The label's on the day. While either lasts, the longer of this and the product's now is gone by.</summary>
    public short? KeepOffHours { get; set; }
    public bool KeepOffUntilDry { get; set; }
    public string Note { get; set; } = "";
    public Guid? SprayedBy { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public List<SprayBedEntity> Beds { get; } = [];
    public List<SprayPlantingEntity> Plantings { get; } = [];
    public List<SprayGroundEntity> Grounds { get; } = [];
}

/// <summary>A lawn or a hedge that was sprayed.</summary>
public sealed class SprayGroundEntity
{
    public Guid SprayId { get; set; }
    public SprayEntity Spray { get; set; } = null!;
    public Guid GroundId { get; set; }
    public GroundEntity Ground { get; set; } = null!;
}

/// <summary>A lawn or a hedge: looked after and not planted, so it's never a bed.</summary>
public sealed class GroundEntity : IMayBeLeft
{
    public Guid? LeftWith { get; set; }
    /// <summary>Said by the database.</summary>
    public DateTimeOffset AddedAt { get; set; }
    public Guid Id { get; set; }
    public short Kind { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    /// <summary>Where it is on an area's map: two corners of a lawn, or a hedge's ends. All five or none.</summary>
    public Guid? AreaId { get; set; }
    public int? X1Cm { get; set; }
    public int? Y1Cm { get; set; }
    public int? X2Cm { get; set; }
    public int? Y2Cm { get; set; }
    public bool Round { get; set; }
    /// <summary>As somebody measured it. Null, and the map is all there is to go by.</summary>
    public int? SquareMetres { get; set; }
    public int? LengthCm { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }

    public Rules.Line? Line => (X1Cm, Y1Cm, X2Cm, Y2Cm) is ({ } x1, { } y1, { } x2, { } y2) ? new(x1, y1, x2, y2) : null;
}

/// <summary>A chore somebody set up. When it's due isn't kept: it's worked out from this and its records (<see cref="Rules.ChoreRules"/>).</summary>
public sealed class ChoreEntity : IMayBeLeft
{
    public Guid? LeftWith { get; set; }
    public Guid Id { get; set; }
    public short Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>What it's done to, one of these at most. None is the whole garden.</summary>
    public Guid? GroundId { get; set; }
    public GroundEntity? Ground { get; set; }
    public Guid? BedId { get; set; }
    public BedEntity? Bed { get; set; }
    public Guid? AreaId { get; set; }
    public AreaEntity? Area { get; set; }
    public short? EveryCount { get; set; }
    public short? EveryUnit { get; set; }
    /// <summary>A bit for each month it's for, January first. None is all year.</summary>
    public short Months { get; set; }
    public short? OtherCount { get; set; }
    public short? OtherUnit { get; set; }
    public DateOnly? Once { get; set; }
    public DateOnly StartedOn { get; set; }
    /// <summary>A day somebody chose, until it's next done.</summary>
    public DateOnly? PutOffTo { get; set; }
    public DateTimeOffset? PutOffAt { get; set; }
    /// <summary><see cref="Rules.DayWants"/>.</summary>
    public short Wants { get; set; }
    public Guid? PersonId { get; set; }
    public string[] Steps { get; set; } = [];
    public string Tools { get; set; } = "";
    public string Note { get; set; } = "";
    public bool MakesWaste { get; set; }
    public string Product { get; set; } = "";
    public bool WaterIn { get; set; }
    public Guid? SprayProductId { get; set; }
    public SprayProductEntity? SprayProduct { get; set; }
    /// <summary>Somebody's coming, until it's next done.</summary>
    public DateOnly? BookedOn { get; set; }
    public DateTimeOffset? BookedAt { get; set; }
    public TimeOnly? BookedFrom { get; set; }
    public TimeOnly? BookedTo { get; set; }
    public string BookedWho { get; set; } = "";
    public string BookedPhone { get; set; } = "";
    public string BookedNote { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One time a chore was done or skipped. It stays when the chore goes.</summary>
public sealed class ChoreRecordEntity : IMayBeLeft
{
    public Guid? LeftWith { get; set; }
    public Guid Id { get; set; }
    public Guid? ChoreId { get; set; }
    public Guid? GroundId { get; set; }
    public Guid? BedId { get; set; }
    public Guid? AreaId { get; set; }
    public short Kind { get; set; }
    /// <summary>What it was called then: "Mow Back lawn".</summary>
    public string Title { get; set; } = "";
    public DateOnly DoneOn { get; set; }
    /// <summary>What the next is counted from (<see cref="Rules.ChoreTurn.From"/>).</summary>
    public DateOnly CountsFrom { get; set; }
    public bool Skipped { get; set; }
    public Guid? PersonId { get; set; }
    /// <summary>Who came, when it was booked.</summary>
    public string Who { get; set; } = "";
    public Guid? RecordedBy { get; set; }
    public string Note { get; set; } = "";
    public string Product { get; set; } = "";
    public string Amount { get; set; } = "";
    public bool WaterIn { get; set; }
    public DateOnly? WateredOn { get; set; }
    /// <summary>The spray that made it, which it goes with.</summary>
    public Guid? SprayId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>A bed that was sprayed all over.</summary>
public sealed class SprayBedEntity
{
    public Guid SprayId { get; set; }
    public Guid BedId { get; set; }
    public BedEntity Bed { get; set; } = null!;
    /// <summary>It was a tree then, so the spray is on whatever is picked from it, though it's called something else since.</summary>
    public bool Tree { get; set; }
}

/// <summary>Something that was sprayed, by name or with its bed. It keeps this wherever it's moved.</summary>
public sealed class SprayPlantingEntity
{
    public Guid SprayId { get; set; }
    public SprayEntity Spray { get; set; } = null!;
    public Guid PlantingId { get; set; }
    public PlantingEntity Planting { get; set; } = null!;
}

/// <summary>Something that was moved, so a spray recorded later still finds what was in its bed that day.</summary>
public sealed class PlantingMoveEntity
{
    public Guid Id { get; set; }
    public Guid PlantingId { get; set; }
    /// <summary>Kept once the bed has been removed, for a spray of it that comes late.</summary>
    public Guid? FromBedId { get; set; }
    public Guid? ToBedId { get; set; }
    /// <summary>The first day it was in the new one, and the last in the old. One day when that was said; from its last move until it was recorded when not.</summary>
    public DateOnly ArrivedOn { get; set; }
    public DateOnly LeftOn { get; set; }
    /// <summary>When it was recorded.</summary>
    public DateTimeOffset MovedAt { get; set; }
}

/// <summary>Someone who asked to be told when the weather looks suitable.</summary>
public sealed class SprayWaitEntity
{
    public Guid Id { get; set; }
    /// <summary>Null for anything.</summary>
    public Guid? ProductId { get; set; }
    public SprayProductEntity? Product { get; set; }
    /// <summary>Who asked, which is who's told. Null for a sign-in that's nobody's yet.</summary>
    public Guid? PersonId { get; set; }
    /// <summary>The sign-in that was theirs, for the version before, which knows nothing of <see cref="PersonId"/>. Goes in step 14 of docs/design/homes-apart.md.</summary>
    public string Subject { get; set; } = "";
    public DateTimeOffset Until { get; set; }
}
