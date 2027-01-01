using System.Globalization;
using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.Web;

/// <summary>How the API's values read on a page.</summary>
internal static class GardenText
{
    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    public static IReadOnlyList<string> Months { get; } = [.. Here.DateTimeFormat.MonthNames.Take(12)];
    public static (BedKind Value, string Name)[] Kinds { get; } = [(BedKind.Bed, "Bed, in the ground"), (BedKind.Raised, "Raised bed"), (BedKind.Pot, "Pot"), (BedKind.Tree, "Tree")];
    public static (Sun Value, string Name)[] Suns { get; } = [(Sun.Unspecified, "Not said"), (Sun.Full, "Full sun"), (Sun.Part, "Part shade"), (Sun.Shade, "Shade")];
    public static (Start Value, string Name)[] Starts { get; } = [(Start.Unspecified, "Not said"), (Start.Direct, "Seed, where it grows"), (Start.Tray, "Seed in a tray"), (Start.Seedling, "Seedling"), (Start.Cutting, "Clove, tuber, runner or cutting")];
    public static (Family Value, string Name)[] Families { get; } = [.. Enum.GetValues<Family>().Select(f => (f, f == Family.Unspecified ? "Not said" : Rotation.Name(f)))];
    public static (Frost Value, string Name)[] Frosts { get; } = [(Frost.Unspecified, "Not said"), (Frost.Tender, "Any frost harms it"), (Frost.Light, "It takes a light one"), (Frost.Hardy, "It doesn't mind")];
    public static (Outcome Value, string Name)[] Outcomes { get; } = [(Outcome.Well, "Went well"), (Outcome.SoSo, "So-so"), (Outcome.Failed, "Didn't work")];
    public static (HarvestUnit Value, string Name)[] Units { get; } = [(HarvestUnit.Gram, "Grams"), (HarvestUnit.Kilogram, "Kilograms"), (HarvestUnit.Each, "Just a number"), (HarvestUnit.Bunch, "Bunches")];

    public static (SeedOrigin Value, string Name)[] Origins { get; } = [(SeedOrigin.Bought, "Bought"), (SeedOrigin.Saved, "Saved from our own"), (SeedOrigin.Given, "Given to us")];
    public static (SeedLeft Value, string Name)[] SomeLeft { get; } = [(SeedLeft.Plenty, "Plenty"), (SeedLeft.Some, "Some"), (SeedLeft.NearlyOut, "Nearly out")];
    public static (SeedLeft Value, string Name)[] Lefts { get; } = [.. SomeLeft, (SeedLeft.None, "None")];
    public static (CameUp Value, string Name)[] CameUps { get; } = [(CameUp.Well, "Came up well"), (CameUp.Patchy, "Came up patchy"), (CameUp.Hardly, "Hardly came up")];

    public static string Of<T>((T Value, string Name)[] names, T value) where T : struct => names.FirstOrDefault(n => n.Value.Equals(value)).Name ?? "";

    public static DateOnly? Day(string day) => DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    /// <summary>Standing alone: "Today", "Friday 1 January".</summary>
    public static string Day(string day, DateOnly today) => Day(day) is { } d && JobRules.Day(d, today) is var said ? char.ToUpper(said[0], Here) + said[1..] : "";

    public static (BedShape Value, string Name)[] Shapes { get; } = [(BedShape.Rectangle, "Rectangle"), (BedShape.Round, "Round")];

    /// <summary>"2.4 m", "40 cm".</summary>
    public static string Length(int cm) => cm < 100 ? $"{cm} cm" : (cm / 100m).ToString("0.##", CultureInfo.InvariantCulture) + " m";

    /// <summary>"2.4 × 1.2 m", "40 cm across", or in the words it was given.</summary>
    public static string Size(Bed bed) => bed.WidthCm == 0 ? bed.Size : bed.Shape == BedShape.Round ? Length(bed.WidthCm) + " across" : Sides(bed.WidthCm, bed.LengthCm);
    public static string Sides(int width, int length) => (width < 100) == (length < 100) ? $"{Length(width).Split(' ')[0]} × {Length(length)}" : $"{Length(width)} × {Length(length)}";

    public static (SupportKind Value, string Name)[] Supports { get; } = [(SupportKind.Trellis, "Trellis"), (SupportKind.Fence, "Fence"), (SupportKind.Arch, "Arch"), (SupportKind.Stakes, "Stakes or a teepee"), (SupportKind.Wall, "Wall")];
    public static (Edge Value, string Name)[] Edges { get; } = [(Edge.North, "The north edge"), (Edge.East, "The east edge"), (Edge.South, "The south edge"), (Edge.West, "The west edge"), (Edge.Middle, "The middle")];

    public static (ChoreKind Value, string Name)[] ChoreKinds { get; } = [.. Enum.GetValues<ChoreKind>().Where(k => k is not (ChoreKind.Unspecified or ChoreKind.Own)).Select(k => (k, ChoreRules.Verb(k))), (ChoreKind.Own, "Something else")];
    public static (DayWanted Value, string Name)[] DaysWanted { get; } = [(DayWanted.Dry, "A dry day"), (DayWanted.NotWindy, "Not a windy day"), (DayWanted.BeforeRain, "The day before rain"), (DayWanted.AfterRain, "The day after rain")];
    public static (EveryUnit Value, string Name)[] Everys { get; } = [(EveryUnit.Days, "days"), (EveryUnit.Weeks, "weeks"), (EveryUnit.Months, "months")];

    /// <summary>"Lawn · About 40 m² · Front garden".</summary>
    public static string Ground(Ground g) => string.Join(" · ", new[] { g.Kind == GroundKind.Lawn ? "Lawn" : "Hedge", g.Size, g.AreaName }.Where(t => t.Length > 0));

    /// <summary>"9 am to 11 am", or "from 9 am". Empty without a time.</summary>
    public static string Hours(ChoreBooking b)
    {
        static string Clock(string at) => SprayRules.Clock(new(DateOnly.MinValue.AddDays(1).ToDateTime(TimeOnly.ParseExact(at, "HH:mm", CultureInfo.InvariantCulture)), TimeSpan.Zero));
        return b.From.Length == 0 ? "" : b.To.Length == 0 ? "from " + Clock(b.From) : $"{Clock(b.From)} to {Clock(b.To)}";
    }

    /// <summary>"Booked for tomorrow, 9 am to 11 am, with Green Edges", "Due Tuesday 5 January", "Was due yesterday". For one that isn't due, what sort it is.</summary>
    public static string When(Chore c, DateOnly today)
    {
        if (c.Over) return "Done with";
        if (c.Booking is { } b && Day(b.On) is { } on) return $"{(on < today ? "Was booked for" : "Booked for")} {string.Join(", ", new[] { JobRules.Day(on, today), Hours(b), b.Who.Length > 0 ? "with " + b.Who : "" }.Where(t => t.Length > 0))}";
        if (Day(c.NextDue) is not { } due) return "When it's needed";
        // It says itself when it was due, and why it's another day.
        return Day(c.OfferedOn) is { } offered && offered != due ? $"For {JobRules.Day(offered, today)}" : $"{(due < today ? "Was due" : "Due")} {JobRules.Day(due, today)}";
    }

    public static (MayClimb Value, string Name)[] Climbs { get; } = [(MayClimb.NotSaid, "Not sure"), (MayClimb.Yes, "Yes"), (MayClimb.No, "No")];

    /// <summary>What goes when a bed does, besides itself: what's on it to climb, and what in other beds climbs that. Empty when there's nothing.</summary>
    public static string Goes(IEnumerable<Support> supports, string bed)
    {
        List<Support> its = [.. supports.Where(s => s.BedId == bed)];
        if (its.Count == 0) return "";
        List<string> climbing = [.. its.SelectMany(s => s.Climbing).Select(c => $"the {JobRules.Name(c.PlantName)} in {c.BedName}").Distinct()];
        return $"What's on it to climb goes too: {JobRules.List([.. its.Select(s => s.Name.Length > 0 ? s.Name : Of(Supports, s.Kind).ToLowerInvariant())])}.{(climbing.Count > 0 ? $" That leaves {JobRules.List(climbing)} with nothing to climb." : "")}";
    }

    /// <summary>With whether it climbs, when that's been said.</summary>
    public static Plant Climbing(this Plant plant, bool? climbs)
    {
        if (climbs is { } does) plant.Climbs = does;
        return plant;
    }

    /// <summary>With the answer to whether its plant climbs, when there's been one.</summary>
    public static Planting Climbing(this Planting planting, bool? climbs)
    {
        if (climbs is { } does) planting.Climbs = does;
        return planting;
    }

    /// <summary>With what it climbs, when the page asked. Null leaves it as it is.</summary>
    public static Planting With(this Planting planting, string? support)
    {
        if (support is not null) planting.SupportId = support;
        return planting;
    }

    /// <summary>"1.8 m high, 2.4 m long · Beans, cucumbers".</summary>
    public static string Support(Support s) => string.Join(" · ", new[] { $"{Length(s.HeightCm)} high{(s.LengthCm > 0 ? $", {Length(s.LengthCm)} long" : "")}", JobRules.List([.. s.Climbing.Select(c => c.PlantName).Distinct()]) }.Where(t => t.Length > 0));

    /// <summary>What the map marks, in words.</summary>
    public static (Mark Value, string Name, string Icon)[] Marks { get; } = [(Mark.NeedsWater, "Needs water", "drop"), (Mark.NeedsFilling, "Needs filling", "drop"), (Mark.Ready, "Ready to pick", "check"), (Mark.Frost, "Frost's likely tonight", "thermometer"), (Mark.NoPicking, "Sprayed: no picking yet", "spray")];

    /// <summary>"3 days before picking", as its label says.</summary>
    /// <summary>"Tomorrow, Wednesday": right even on a page that's read another day.</summary>
    public static string Named(DateOnly day, DateOnly today) => SprayRules.Day(day, today) is var said ? char.ToUpper(said[0], Here) + said[1..] : "";

    /// <summary>"Yesterday, Monday, 7:30 am", at home.</summary>
    /// <param name="within">In the middle of a sentence: "yesterday, Monday, 7:30 am".</param>
    public static string Moment(string at, GardenClock clock, bool within = false) => DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture) is var when
        ? $"{(within ? SprayRules.Day(clock.DayOf(when), clock.Today) : Named(clock.DayOf(when), clock.Today))}, {TimeZoneInfo.ConvertTime(when, clock.Zone).ToString(Wording.Time, System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant()}" : "";

    public static string Withheld(SprayProduct p) => !p.HasWithholdingDays ? "no days before picking recorded" : p.WithholdingDays switch { 0 => "no wait before picking", 1 => "1 day before picking", var days => $"{days} days before picking" };

    public static (Found Value, string Name)[] Founds { get; } = [(Found.Empty, "Empty"), (Found.AboutHalf, "About half"), (Found.NearlyFull, "Nearly full"), (Found.Unspecified, "Didn't look")];
    /// <summary>What a float shows: short enough for five across a phone. The words are what's read out.</summary>
    public static (Found Value, string Name, string Words)[] Floats { get; } = [(Found.Empty, "Empty", "empty"), (Found.Quarter, "¼", "a quarter"), (Found.AboutHalf, "½", "half"), (Found.ThreeQuarters, "¾", "about three quarters"), (Found.Full, "Full", "full")];
    public static string Was(Found found) => found == Found.Unspecified ? "" : Floats.FirstOrDefault(f => f.Value == found).Words ?? Of(Founds, found).ToLowerInvariant();

    /// <summary>"About a third left. Fill it by Thu 1 January."</summary>
    public static string Level(Water water, DateOnly today) => $"{char.ToUpper(water.About[0], Here)}{water.About[1..]}.{(Day(water.FillBy) is { } by ? $" Fill it {(by == today ? "today" : "by " + JobRules.Day(by, today))}." : "")}";

    /// <summary>"today", "yesterday", "on Sat 20 December".</summary>
    public static string On(DateOnly day, DateOnly today) => (today.DayNumber - day.DayNumber) switch { 0 => "today", 1 => "yesterday", _ => "on " + JobRules.Day(day, today) };

    /// <summary>All of a bed the map shows, for someone who can't see it: "Box 1, raised bed, 2 × 1 m. Lettuce. Needs water."</summary>
    public static string Says(Bed bed) => string.Concat(((string[])
    [
        string.Join(", ", ((string[])[bed.Name, Kind(bed).ToLowerInvariant(), Size(bed)]).Where(t => t.Length > 0)), string.Join(", ", bed.Growing.Select(g => g.PlantName).Distinct()),
        .. Marks.Where(m => bed.Marks.Contains(m.Value)).Select(m => m.Name), bed.Water is { Known: true } water ? "Water: " + water.About : "",
    ]).Where(t => t.Length > 0).Select(t => t + ". ")).TrimEnd();

    /// <summary>Which way is north on the map, in words.</summary>
    public static string North(int bearing) => bearing switch { 0 => "north is up", 90 => "north is to the left", 180 => "north is down", 270 => "north is to the right", _ => $"north is {360 - bearing}° clockwise from up" };

    private static string Kind(Bed bed) => bed.ReservoirLitres > 0 ? "Wicking box" : Of(Kinds, bed.Kind);

    public static string Bed(Bed bed) => string.Join(" · ", ((string[])[Kind(bed), Size(bed), bed.Sun == Sun.Unspecified ? "" : Of(Suns, bed.Sun)]).Where(t => t.Length > 0));

    public static (Layout Value, string Name)[] Layouts { get; } = [(Layout.Unspecified, "Not said"), (Layout.Block, "A block"), (Layout.Rows, "Rows")];

    /// <summary>"12 plants · Ready from Sat 3 January". While a spray's in the way it's only expected, and once it would be ready only the spray is said.</summary>
    public static string Growing(Growing g, DateOnly today) => string.Join(" · ", ((string[])[Count(g.Count), g.NoPicking.TrimEnd('.'),
        g.NoPicking.Length == 0 ? Ready(g.ReadyOn, g.Ready, today) : Day(g.ReadyOn) is { } by && by > today ? $"Expected {JobRules.Day(by, today)}" : "", g.NeedsSupport ? "Nothing to climb yet" : ""]).Where(t => t.Length > 0));
    public static string Count(int n) => n switch { 0 => "", 1 => "1 plant", _ => $"{n:#,0} plants" };

    /// <summary>Not the whole of its bed.</summary>
    public static bool IsPart(FreeSpace space) => space.Where != Rules.ClearSpace.All;

    /// <summary>The form to plant something in a clear space.</summary>
    public static string PlantAt(FreeSpace space) => $"/potager/plantings/new?bed={space.BedId}&x={space.Patch.XCm + space.Patch.WidthCm / 2}&y={space.Patch.YCm + space.Patch.LengthCm / 2}";
    /// <summary>The same, among beds of every area.</summary>
    public static string Among(Bed bed) => string.Join(" · ", new[] { bed.AreaName, Bed(bed) }.Where(t => t.Length > 0));

    /// <summary>"Small box 2, Patio": where a planting is. Empty when its bed has gone.</summary>
    public static string In(Planting p) => JobRules.In(p.BedName, p.AreaName);

    /// <summary>"August to January", "All year", or nothing.</summary>
    public static string Window(Plant p) => Window(p.SowFrom, p.SowTo);
    public static string Window(int from, int to) => SowingWindow.Of(from, to) is not { } w ? "" : w.AllYear ? "All year" : w.From == w.To ? Months[w.From - 1] : $"{Months[w.From - 1]} to {Months[w.To - 1]}";

    /// <summary>"Beans ‘Blue Lake’".</summary>
    public static string Named(string plant, string variety) => variety.Length == 0 ? plant : $"{plant} ‘{variety}’";

    /// <summary>"Nearly out · packed 2024 · shed tin".</summary>
    public static string Packet(SeedPacket p) => string.Join(" · ", ((string[])
    [
        p.Left == SeedLeft.None ? "None left" : Of(Lefts, p.Left),
        p.Origin == SeedOrigin.Saved ? Day(p.PackedOn) is { } saved ? $"saved from our own, {saved.ToString("MMMM yyyy", Here)}" : "saved from our own" : Day(p.PackedOn) is { } packed ? $"packed {packed.Year}" : "",
        p.Age == SeedAge.UseThisSeason ? "use this season" : "", p.KeptIn,
    ]).Where(t => t.Length > 0));

    public static string Between(int from, int to, string unit) => from == 0 ? "" : to == 0 || to == from ? $"{from:#,0} {unit}" : $"{from:#,0} to {to:#,0} {unit}";

    public static string Amount(double amount, HarvestUnit unit) => HarvestRules.Say((decimal)amount, (Measure)unit);

    /// <summary>Of a planting: "Ready now", "Ready from Sat 3 January".</summary>
    public static string Ready(string readyOn, bool ready, DateOnly today) => ready ? "Ready to pick" : readyOn.Length == 0 ? "" : $"Ready from {JobRules.Day(Day(readyOn)!.Value, today)}";

    /// <summary>The source that's said once at the foot of a list and not on each: the one most have. Null when no two share one.</summary>
    public static string? Usual(IEnumerable<string> sources) => sources.GroupBy(s => s).OrderByDescending(s => s.Count()).FirstOrDefault(s => s.Count() > 1)?.Key;
    public static string From(string usual, bool all) => all ? $"From {usual}." : $"From {usual}, unless it says otherwise.";
}

/// <summary>Whether a plant needs something to climb, as a page asks it.</summary>
public enum MayClimb { NotSaid, Yes, No }
