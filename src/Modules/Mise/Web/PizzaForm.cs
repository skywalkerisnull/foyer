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
public sealed class PizzaForm : MakingForm
{
    public string DoughId { get; set => field = value ?? ""; } = "";
    public List<PizzaRow> Kinds { get; set => field = value ?? []; } = [];

    public const string Saved = "saved:";

    /// <summary>How many are chosen: one of each kind when it doesn't say.</summary>
    public override int Chosen => Filled.Sum(k => Math.Max(0, k.Count ?? 1));

    /// <summary>The kinds with anything in them; an empty card is as good as none.</summary>
    public IEnumerable<PizzaRow> Filled => Kinds.Where(k => !k.Blank);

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

        if (ApplyLater(command, latest, that)) return Done();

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

        return false;
    }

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

    /// <summary>The pizzas as the API takes them. <paramref name="lines"/> reads a card's toppings; <paramref name="sizeMm"/> is <see cref="Size"/> read.</summary>
    public async Task<MealPizza> ToMealAsync(int sizeMm, Func<string, Task<IReadOnlyList<Ingredient>>> lines)
    {
        var meal = new MealPizza { SizeMm = sizeMm };
        if (Tonight is { } tonight) meal.Tonight = tonight;
        foreach (var row in Filled) meal.Pizzas.Add(new Pizza { Name = (row.Name ?? "").Trim(), Count = row.Count ?? 1, WrittenMm = row.WrittenMm, Toppings = { await lines(row.Toppings ?? "") } });
        return meal;
    }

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
