using System.Globalization;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>
/// The pizza page's fields, posted whole each time. Every button but Plan and Save carries <see cref="Command"/>, which
/// <see cref="Apply"/> carries out before the page is shown again. A field left empty is posted as nothing, which is null. Pure.
/// </summary>
public sealed class PizzaForm
{
    public string DoughId { get; set => field = value ?? ""; } = "";
    /// <summary>The night, "2026-12-26", and its meal, for a new one.</summary>
    public string Date { get; set => field = value ?? ""; } = "";
    public int Slot { get; set; }
    /// <summary>How big, as typed, in the home's own measure.</summary>
    public string Size { get; set => field = value ?? ""; } = "";
    /// <summary>How many to make altogether.</summary>
    public int? Total { get; set; }
    /// <summary>How many are for that night; blank works it out from who's eating.</summary>
    public int? Tonight { get; set; }
    public List<PizzaRow> Kinds { get; set => field = value ?? []; } = [];
    public List<LaterRow> Later { get; set => field = value ?? []; } = [];
    public string? Command { get; set; }

    public const string Look = "look", Add = "add", Vote = "vote", PlanLater = "later", MakeChosen = "chosen";
    public const string Saved = "saved:", Remove = "remove:", Keep = "keep:", NotLater = "unlater:";

    /// <summary>How many are chosen: one of each kind when it doesn't say.</summary>
    public int Chosen => Filled.Sum(k => Math.Max(0, k.Count ?? 1));

    /// <summary>The kinds with anything in them; an empty card is as good as none.</summary>
    public IEnumerable<PizzaRow> Filled => Kinds.Where(k => !k.Blank);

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

    public static PizzaForm New(int count, string size, IReadOnlyList<Recipe> doughs, string? date, MealSlot slot, bool anySaved) => new()
    {
        Total = count, Size = size, DoughId = doughs.Count > 0 ? doughs[0].Id : "", Date = date ?? "", Slot = (int)slot, Kinds = anySaved ? [] : [new PizzaRow { Count = 1 }],
    };

    public static PizzaForm From(MealEntry entry, bool inches) => new()
    {
        DoughId = entry.RecipeId, Date = entry.Date, Slot = (int)entry.Slot, Size = PizzaSize.Number(entry.Pizza.SizeMm, inches), Total = entry.Pizza.Made,
        Tonight = entry.Pizza.HasTonight ? entry.Pizza.Tonight : null,
        Kinds = [.. entry.Pizza.Pizzas.Select(p => new PizzaRow { Name = p.Name, Count = p.Count, Toppings = IngredientParser.ToText(p.Toppings), WrittenMm = p.WrittenMm })],
    };

    /// <summary>
    /// Carries out <see cref="Command"/>. True when it only changed the form (show it again); false for a save, and for <see cref="Vote"/> and
    /// <see cref="Keep"/>, which are the page's to do and stay in <see cref="Command"/>.
    /// </summary>
    /// <param name="that">How many are for that night when nobody has said.</param>
    public bool Apply(IReadOnlyList<SavedPizza> saved, int latest, int that)
    {
        if (string.IsNullOrEmpty(Command)) return false;
        var command = Command;
        if (command is Look) return Done();
        if (command is Add)
        {
            if (Kinds.Count < PizzaRules.KindsMax) Kinds.Add(new PizzaRow { Count = 1 });
            return Done();
        }

        if (command is MakeChosen)
        {
            Total = Math.Max(1, Chosen);
            return Done();
        }

        if (command is PlanLater)
        {
            Later.Add(NextLater(latest, that));
            return Done();
        }

        if (command.StartsWith(Saved, StringComparison.Ordinal))
        {
            if (saved.FirstOrDefault(s => s.Id == command[Saved.Length..]) is { } pizza) Put(pizza);
            return Done();
        }

        if (At(command, Remove) is { } gone)
        {
            if (gone < Kinds.Count) Kinds.RemoveAt(gone);
            return Done();
        }

        if (At(command, NotLater) is { } not)
        {
            if (not < Later.Count) Later.RemoveAt(not);
            return Done();
        }

        return false;
    }

    private bool Done()
    {
        Command = null;
        return true;
    }

    /// <summary>The row a command names, or null when it's another command.</summary>
    public static int? At(string? command, string verb) =>
        command is not null && command.StartsWith(verb, StringComparison.Ordinal) && int.TryParse(command[verb.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;

    /// <summary>One more of a saved pizza: a card of its own, or one more on the card it has.</summary>
    private void Put(SavedPizza pizza)
    {
        if (Kinds.FirstOrDefault(k => PizzaRules.Key(k.Name ?? "") == PizzaRules.Key(pizza.Name)) is { } there)
        {
            there.Count = (there.Count ?? 0) + 1;
            return;
        }

        Kinds.RemoveAll(k => k.Blank);
        if (Kinds.Count < PizzaRules.KindsMax) Kinds.Add(new PizzaRow { Name = pizza.Name, Count = 1, Toppings = IngredientParser.ToText(pizza.Toppings), WrittenMm = pizza.WrittenMm });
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

    /// <summary>The pizzas as the API takes them. <paramref name="lines"/> reads a card's toppings; <paramref name="sizeMm"/> is <see cref="Size"/> read.</summary>
    public async Task<MealPizza> ToMealAsync(int sizeMm, Func<string, Task<IReadOnlyList<Ingredient>>> lines)
    {
        var meal = new MealPizza { SizeMm = sizeMm };
        if (Tonight is { } tonight) meal.Tonight = tonight;
        foreach (var row in Filled) meal.Pizzas.Add(new Pizza { Name = (row.Name ?? "").Trim(), Count = row.Count ?? 1, WrittenMm = row.WrittenMm, Toppings = { await lines(row.Toppings ?? "") } });
        return meal;
    }

    /// <summary>The leftovers meals to plan from it: one for each day and meal, with everything said for it.</summary>
    public IEnumerable<MealEntry> LaterMeals(string entryId) => Later.Where(l => l.Date is { Length: > 0 } && l.Count is null or > 0).GroupBy(l => (l.Date, l.Slot)).Select(day =>
    {
        var meal = new MealEntry { Kind = MealKind.Leftovers, LeftoversOfEntryId = entryId, Date = day.Key.Date ?? "", Slot = MealSlots.Parse(day.Key.Slot) ?? MealSlot.Dinner };
        // With no number said, as many as whoever's eating needs of what's left.
        meal.LeftoverPizzas.AddRange(day.Where(l => l.Count is > 0).Select(l => new LeftoverPizza { Name = l.Which ?? "", Count = l.Count!.Value }));
        return meal;
    });
}

/// <summary>One kind of pizza on the page: its toppings are lines, read as a recipe's are.</summary>
public sealed class PizzaRow
{
    public string? Name { get; set; } = "";
    public int? Count { get; set; }
    public string? Toppings { get; set; } = "";
    /// <summary>The size its toppings were written for; 0 is the home's usual now.</summary>
    public int WrittenMm { get; set; }

    public bool Blank => string.IsNullOrWhiteSpace(Name) && string.IsNullOrWhiteSpace(Toppings);

    /// <summary>"tomato passata, fresh mozzarella, basil leaves".</summary>
    public string ToppingsLine => string.Join(", ", IngredientParser.ParseLines(RecipeForm.Lines(Toppings ?? "")).Select(t => t.Name));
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
