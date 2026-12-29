using System.Globalization;

namespace Potager.Rules;

/// <summary>Kept in the database: only ever added to.</summary>
public enum Measure : short { Gram = 1, Kilogram = 2, Each = 3, Bunch = 4 }

/// <summary>Three months, as they're reckoned in Australia: summer begins on 1 December.</summary>
public sealed record GardenSeason(string Name, DateOnly From, DateOnly To)
{
    public static GardenSeason Of(DateOnly day)
    {
        var from = new DateOnly(day.Year, day.Month, 1).AddMonths(-(day.Month % 3));
        var name = from.Month switch { 12 => "Summer", 3 => "Autumn", 6 => "Winter", _ => "Spring" };
        return new(from.Month == 12 ? $"{name} {from.Year}–{(from.Year + 1) % 100:00}" : $"{name} {from.Year}", from, from.AddMonths(3).AddDays(-1));
    }
}

public sealed record Picked(Guid PlantId, string Plant, decimal Amount, Measure Unit);

public static class HarvestRules
{
    public const decimal Most = 100_000;
    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>By plant. Weights are added together, whichever they were given in; numbers and bunches can't be.</summary>
    public static IReadOnlyList<Picked> Totals(IEnumerable<Picked> harvests) =>
    [
        .. from h in harvests.Select(h => h.Unit == Measure.Kilogram ? h with { Amount = h.Amount * 1000, Unit = Measure.Gram } : h)
           group h.Amount by (h.PlantId, h.Plant, h.Unit) into same
           orderby same.Key.Plant, same.Key.Unit
           let sum = same.Sum()
           select same.Key.Unit == Measure.Gram && sum >= 1000 ? new Picked(same.Key.PlantId, same.Key.Plant, sum / 1000, Measure.Kilogram) : new Picked(same.Key.PlantId, same.Key.Plant, sum, same.Key.Unit),
    ];

    /// <summary>What's picked says a plant is ready in the garden now, so only for this many days after, unless the home has it otherwise.</summary>
    public const int PantryDays = 14;

    public static bool ForPantry(DateOnly picked, DateOnly today, int days = PantryDays) => picked <= today && picked >= today.AddDays(-days);

    /// <summary>As the home has it, or what's usual for one that was wanted there and is waiting: fewer days since don't drop it.</summary>
    public static bool ForPantry(DateOnly picked, DateOnly today, int days, bool waiting) => ForPantry(picked, today, waiting ? Math.Max(days, PantryDays) : days);

    /// <summary>Of those days: "in the last two weeks".</summary>
    public static string Lately(int days) => days switch { 1 => "today or yesterday", 7 => "in the last week", 14 => "in the last two weeks", _ => $"in the last {days} days" };

    /// <summary>What Mise's pantry says of it: "Picked 27 December: 1.2 kg".</summary>
    public static string PantryNote(DateOnly picked, decimal amount, Measure unit) => $"Picked {picked.ToString("d MMMM", Here)}: {Say(amount, unit)}";

    /// <summary>"1.2 kg", "6", "2 bunches".</summary>
    public static string Say(decimal amount, Measure unit)
    {
        var n = amount.ToString("#,0.###", Here);
        return unit switch { Measure.Gram => $"{n} g", Measure.Kilogram => $"{n} kg", Measure.Bunch => amount == 1 ? "1 bunch" : $"{n} bunches", _ => n };
    }
}
