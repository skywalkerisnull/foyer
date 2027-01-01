using System.Globalization;
using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>What the pages for a meal that makes several share: how many, who gets them, and the days the rest are for. Pure.</summary>
public abstract class MakingForm
{
    /// <summary>The night, "2026-12-26", and its meal, for a new one.</summary>
    public string Date { get; set => field = value ?? ""; } = "";
    public int Slot { get; set; }
    /// <summary>How big, as typed, in the home's own measure.</summary>
    public string Size { get; set => field = value ?? ""; } = "";
    /// <summary>How many to make altogether.</summary>
    public int? Total { get; set; }
    /// <summary>How many are for that night; blank works it out from who's eating.</summary>
    public int? Tonight { get; set; }
    public List<LaterRow> Later { get; set => field = value ?? []; } = [];
    public string? Command { get; set; }

    public const string Look = "look", Add = "add", Vote = "vote", PlanLater = "later", MakeChosen = "chosen";
    public const string Remove = "remove:", Keep = "keep:", NotLater = "unlater:";

    /// <summary>How many are chosen: one of each kind when it doesn't say.</summary>
    public abstract int Chosen { get; }

    /// <summary>"3 of 4 chosen", "All 4 chosen" or "5 chosen, 1 more than 4".</summary>
    public string ChosenText => Total is not > 0 and not null ? $"{Chosen} chosen" : (Chosen - (Total ?? Chosen)) switch
    {
        0 => Chosen == 1 ? "1 of 1 chosen" : $"All {Chosen} chosen",
        > 0 and var over => $"{Chosen} chosen, {over} more than {Total}",
        _ => $"{Chosen} of {Total} chosen",
    };

    /// <summary>What to do about it when the kinds don't come to the number being made, or null.</summary>
    public string? NotAll => Total is not { } total || total == Chosen ? null
        : Chosen < total ? $"{ChosenText}. Choose {total - Chosen} more, or make {Chosen}." : $"{ChosenText}. Take {Chosen - total} off, or make {Chosen}.";

    /// <summary>The row a command names, or null when it's another command.</summary>
    public static int? At(string? command, string verb) =>
        command is not null && command.StartsWith(verb, StringComparison.Ordinal) && int.TryParse(command[verb.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;

    /// <summary>The commands about later days. False for any other.</summary>
    protected bool ApplyLater(string command, int latest, int that)
    {
        if (command is PlanLater) Later.Add(NextLater(latest, that));
        else if (At(command, NotLater) is not { } not) return false;
        else if (not < Later.Count) Later.RemoveAt(not);
        return true;
    }

    protected bool Done()
    {
        Command = null;
        return true;
    }

    /// <summary>A day for some of what's left: the day after the night or after the last one here, with everything that's still spare.</summary>
    private LaterRow NextLater(int latest, int that)
    {
        var days = DaysLater(latest);
        var next = days.FirstOrDefault(d => Later.All(l => l.Date != d), days.Count > 0 ? days[0] : "");
        return new LaterRow { Date = next, Slot = (int)MealSlot.Dinner, Count = Math.Max(1, Spare(that)) };
    }

    /// <summary>How many are neither for that night nor for a day here. Below 0 is more than are made.</summary>
    public int Spare(int that) => Chosen - (Tonight ?? Math.Min(that, Chosen)) - Later.Sum(l => l.Count ?? 0);

    /// <summary>The days leftovers of this night can be eaten.</summary>
    public IReadOnlyList<string> DaysLater(int latest) => Weeks.TryParse(Date, out var night) ? [.. Enumerable.Range(1, latest).Select(n => Weeks.ToText(night.AddDays(n)))] : [];

    /// <summary>The leftovers meals to plan from it: one for each day and meal, with everything said for it.</summary>
    public IEnumerable<MealEntry> LaterMeals(string entryId) => Later.Where(l => l.Date is { Length: > 0 } && l.Count is null or > 0).GroupBy(l => (l.Date, l.Slot)).Select(day =>
    {
        var meal = new MealEntry { Kind = MealKind.Leftovers, LeftoversOfEntryId = entryId, Date = day.Key.Date ?? "", Slot = MealSlots.Parse(day.Key.Slot) ?? MealSlot.Dinner };
        // With no number said, as many as whoever's eating needs of what's left.
        meal.LeftoverPizzas.AddRange(day.Where(l => l.Count is > 0).Select(l => new LeftoverPizza { Name = l.Which ?? "", Count = l.Count!.Value }));
        return meal;
    });
}

/// <summary>Some of the pizzas for a later day.</summary>
public sealed class LaterRow
{
    public string? Date { get; set; }
    public int Slot { get; set; }
    public int? Count { get; set; }
    /// <summary>Which kind; blank for any of them.</summary>
    public string? Which { get; set; }
}
