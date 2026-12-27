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

    public static string Of<T>((T Value, string Name)[] names, T value) where T : struct => names.FirstOrDefault(n => n.Value.Equals(value)).Name ?? "";

    public static DateOnly? Day(string day) => DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    /// <summary>Standing alone: "Today", "Friday 1 January".</summary>
    public static string Day(string day, DateOnly today) => Day(day) is { } d && JobRules.Day(d, today) is var said ? char.ToUpper(said[0], Here) + said[1..] : "";

    public static string Bed(Bed bed) => string.Join(" · ", ((string[])[Of(Kinds, bed.Kind), bed.Size, bed.Sun == Sun.Unspecified ? "" : Of(Suns, bed.Sun)]).Where(t => t.Length > 0));

    /// <summary>"August to January", "All year", or nothing.</summary>
    public static string Window(Plant p) => SowingWindow.Of(p.SowFrom, p.SowTo) is not { } w ? "" : w.AllYear ? "All year" : w.From == w.To ? Months[w.From - 1] : $"{Months[w.From - 1]} to {Months[w.To - 1]}";

    public static string Between(int from, int to, string unit) => from == 0 ? "" : to == 0 || to == from ? $"{from:#,0} {unit}" : $"{from:#,0} to {to:#,0} {unit}";

    public static string Amount(double amount, HarvestUnit unit) => HarvestRules.Say((decimal)amount, (Measure)unit);

    /// <summary>Of a planting: "Ready now", "Ready from Sat 3 January".</summary>
    public static string Ready(string readyOn, bool ready, DateOnly today) => ready ? "Ready to pick" : readyOn.Length == 0 ? "" : $"Ready from {JobRules.Day(Day(readyOn)!.Value, today)}";
}
