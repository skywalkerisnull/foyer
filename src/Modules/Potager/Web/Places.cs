using System.Globalization;
using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.Web;

/// <summary>
/// The choices under "Where": each bed, and in one that's measured its clear spaces, all of it, or nowhere said. A choice is the bed's id, then <c>:all</c> or
/// <c>:across:down:wide:long</c>. The likeliest is first, which assets/waits.js counts on.
/// </summary>
internal static class Places
{
    public static IReadOnlyList<(string Value, string Name)> In(Bed bed, IEnumerable<FreeSpace> free, Planting? its = null)
    {
        var name = JobRules.In(bed.Name, bed.AreaName) + (bed.Growing.Count == 0 ? " (free)" : "");
        if (bed.WidthCm == 0 || bed.Shape == BedShape.Round || bed.Kind == BedKind.Tree) return [(bed.Id, name)];
        (string, string) all = (bed.Id + ":all", $"All of {bed.Name}, {GardenText.Size(bed)}"), somewhere = (bed.Id, $"{bed.Name}, somewhere in it");
        var spaces = free.Where(f => f.BedId == bed.Id && GardenText.IsPart(f)).Select(f => (Value(bed, f.Patch), $"{bed.Name}, {f.Where}, {GardenText.Sides(f.Patch.WidthCm, f.Patch.LengthCm)}"));
        List<(string Value, string Name)> found = [.. bed.Growing.Count == 0 ? [all, somewhere] : spaces.Append(somewhere).Append(all)];
        if (its?.Patch is { } patch && its.BedId == bed.Id && found.All(f => f.Value != Value(bed, patch))) found.Insert(0, (Value(bed, patch), $"{bed.Name}, {its.Where}, {GardenText.Sides(patch.WidthCm, patch.LengthCm)}"));
        return found;
    }

    /// <summary>What's likeliest for a bed, or what's at a spot in it that was tapped.</summary>
    public static string? First(Bed? bed, IEnumerable<FreeSpace> free, int? x, int? y)
    {
        if (bed is null) return null;
        var choices = In(bed, free);
        if (x is not { } across || y is not { } down) return choices[0].Value;
        return free.FirstOrDefault(f => f.BedId == bed.Id && GardenText.IsPart(f) && across >= f.Patch.XCm && across <= f.Patch.XCm + f.Patch.WidthCm && down >= f.Patch.YCm && down <= f.Patch.YCm + f.Patch.LengthCm) is { } there ? Value(bed, there.Patch)
            : choices[0].Value.EndsWith(":all", StringComparison.Ordinal) ? choices[0].Value : bed.Id;
    }

    public static string Value(Bed bed, Patch? at) => at is null ? bed.Id : at is { XCm: 0, YCm: 0 } && at.WidthCm == bed.WidthCm && at.LengthCm == bed.LengthCm ? bed.Id + ":all" : string.Create(CultureInfo.InvariantCulture, $"{bed.Id}:{at.XCm}:{at.YCm}:{at.WidthCm}:{at.LengthCm}");

    public static string BedOf(string? chosen) => (chosen ?? "").Split(':')[0];

    /// <summary>Null when it isn't said, and a place no bed has for what isn't one, so the API says so.</summary>
    public static Patch? Read(string? chosen, IEnumerable<Bed> beds)
    {
        if ((chosen ?? "").Split(':') is not [var id, .. { Length: > 0 } at]) return null;
        if (at is ["all"]) return beds.FirstOrDefault(b => b.Id == id) is { WidthCm: > 0 } bed ? new() { WidthCm = bed.WidthCm, LengthCm = bed.LengthCm } : null;
        int[] n = [.. at.Select(t => int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1)];
        return n.Length == 4 ? new() { XCm = n[0], YCm = n[1], WidthCm = n[2], LengthCm = n[3] } : new() { WidthCm = -1 };
    }
}
