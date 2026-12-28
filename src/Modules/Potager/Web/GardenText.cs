using System.Globalization;
using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.Web;

/// <summary>How the API's values read on a page.</summary>
internal static class GardenText
{
    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    public static IReadOnlyList<string> Months { get; } = [.. Here.DateTimeFormat.MonthNames.Take(12)];
    public static (BedKind Value, string Name)[] Kinds { get; } = [(BedKind.Bed, "Bed"), (BedKind.Pot, "Pot"), (BedKind.Tree, "Tree")];
    public static (Sun Value, string Name)[] Suns { get; } = [(Sun.Unspecified, "Not said"), (Sun.Full, "Full sun"), (Sun.Part, "Part shade"), (Sun.Shade, "Shade")];
    public static (Start Value, string Name)[] Starts { get; } = [(Start.Unspecified, "Not said"), (Start.Direct, "Seed, where it grows"), (Start.Tray, "Seed in a tray"), (Start.Seedling, "Seedling"), (Start.Cutting, "Clove, tuber, runner or cutting")];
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

    public static string Bed(Bed bed) => string.Join(" · ", ((string[])[Of(Kinds, bed.Kind), bed.Size, bed.Sun == Sun.Unspecified ? "" : Of(Suns, bed.Sun)]).Where(t => t.Length > 0));

    /// <summary>"August to January", "All year", or nothing.</summary>
    public static string Window(Plant p) => SowingWindow.Of(p.SowFrom, p.SowTo) is not { } w ? "" : w.AllYear ? "All year" : w.From == w.To ? Months[w.From - 1] : $"{Months[w.From - 1]} to {Months[w.To - 1]}";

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
}
