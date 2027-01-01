using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;

namespace Mise.Server.Plans;

/// <summary>A meal's own lines, on a pizza, for everyone or as a choice: checked, stored and read one way (ADR-0017). Pure.</summary>
public static class MealLines
{
    public const int WordMax = 40;

    public enum Wrong { Nothing, Name, Amount, Part }

    public static Wrong Problem(IEnumerable<Ingredient> lines)
    {
        foreach (var i in lines)
        {
            if (string.IsNullOrWhiteSpace(i.Name) || i.Name.Length > 200 || i.Note.Length > 500 || i.OriginalText.Length > 500 || i.Unit.Length > 32) return Wrong.Name;
            if (i.HasQuantity && !(i.Quantity is > 0 and <= 100_000)) return Wrong.Amount;
            if (i.HasSecondQuantity && !(i.HasQuantity && i.SecondQuantity is >= 0.0001 and <= 100_000 && i.SecondUnit.Trim().Length > 0)) return Wrong.Amount;
            if (i.Meal is { } meal && (!Enum.IsDefined(meal.Part) || meal.Word.Trim().Length > WordMax || (meal.RecipeId.Length > 0 && !Guid.TryParse(meal.RecipeId, out _)))) return Wrong.Part;
        }

        return Wrong.Nothing;
    }

    public static Ingredient ToLine(LineOfMeal t)
    {
        var line = new Ingredient { Unit = t.Unit, Name = t.Name, Note = t.Note, OriginalText = t.OriginalText, SecondUnit = t.SecondUnit };
        if (t.Quantity is { } quantity) line.Quantity = (double)quantity;
        if (t.SecondQuantity is { } second) line.SecondQuantity = (double)second;
        // A topping with nothing more to say reads as toppings always did.
        if (t.Part != 0 || t.Word.Length > 0 || t.AtTable || t.RecipeId is not null)
            line.Meal = new MealLine { Part = (MealPartKind)t.Part, Word = t.Word, AtTable = t.AtTable, RecipeId = t.RecipeId?.ToString() ?? "", Make = t.Make && t.RecipeId is not null };
        if (t is MealLineEntity { FreezerBatchId: { } batch }) (line.Meal ??= new MealLine()).FreezerBatchId = batch.ToString();
        return line;
    }

    /// <summary>Puts a checked line in a row to store.</summary>
    public static T Fill<T>(T row, Ingredient t, int position) where T : LineOfMeal
    {
        row.Position = position;
        row.Quantity = t.HasQuantity ? Math.Round((decimal)t.Quantity, 4) : null;
        (row.Unit, row.Name, row.Note, row.OriginalText) = (t.Unit.Trim(), t.Name.Trim(), t.Note.Trim(), t.OriginalText.Trim());
        row.SecondQuantity = t.HasSecondQuantity ? Math.Round((decimal)t.SecondQuantity, 4) : null;
        row.SecondUnit = t.HasSecondQuantity ? t.SecondUnit.Trim() : "";
        if (t.Meal is not { } meal) return row;
        (row.Part, row.Word, row.AtTable) = ((short)meal.Part, meal.Word.Trim(), meal.AtTable);
        row.RecipeId = Guid.TryParse(meal.RecipeId, out var recipe) ? recipe : null;
        row.Make = meal.Make && row.RecipeId is not null;
        return row;
    }

    /// <summary>Cooked, or out of the freezer, as a dish of the meal: so the line itself is nothing to buy.</summary>
    public static bool IsDish(Ingredient line) => line.Meal is { } meal && (meal.FreezerBatchId.Length > 0 || (meal.Make && meal.RecipeId.Length > 0));

    /// <summary>Whether its recipe is made for the meal: not bought, and not from the freezer.</summary>
    public static bool IsMade(Ingredient line) => line.Meal is { Make: true, FreezerBatchId.Length: 0, RecipeId.Length: > 0 };

    /// <summary>Whether it goes on once everything's cooked.</summary>
    public static bool IsGarnish(Ingredient line) => line.Meal is { Part: MealPartKind.Garnish };

    public static bool AtTable(Ingredient line) => line.Meal is { AtTable: true };
}
