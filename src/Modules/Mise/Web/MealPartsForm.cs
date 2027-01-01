using System.Globalization;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>The form that puts a meal's parts together (ADR-0017), posted whole each time: every button but Save changes it and shows it again. Pure.</summary>
public sealed class MealPartsForm
{
    public string? Name { get; set; }
    /// <summary>What else it's found by, with commas between.</summary>
    public string? Others { get; set; }
    /// <summary>"all" is the same for everyone, "each" makes several, "sized" several of a size on a dough.</summary>
    public string Makes { get; set => field = value ?? All; } = All;
    /// <summary>What one is called: burger.</summary>
    public string? One { get; set; }
    public int? Count { get; set; }
    public string? Size { get; set; }
    /// <summary>The size the amounts are for, in millimetres, as it was.</summary>
    public int WrittenMm { get; set; }
    public List<PartRow> Parts { get; set => field = value ?? []; } = [];
    public int NewKind { get; set; }
    public string? Command { get; set; }
    /// <summary>Which state of the meal this was drawn from.</summary>
    public string? Revision { get; set; }

    public const string All = "all", Each = "each", Sized = "sized";
    public const string AddPart = "part", Look = "look", Drop = "drop:", Up = "up:", AddTo = "add:", Out = "out:";

    public static MealPartsForm From(SavedMeal meal, bool inches) => new()
    {
        Revision = meal.Revision, Name = meal.Name, Others = string.Join(", ", meal.OtherNames), Makes = meal.Several is null ? All : meal.Several.Sized ? Sized : Each, One = meal.Several?.Each, Count = meal.Several is { Count: > 0 } s ? s.Count : null,
        Size = meal.Several is { SizeMm: > 0 } z ? PizzaSize.Number(z.SizeMm, inches) : "", WrittenMm = meal.Several?.WrittenMm ?? 0,
        Parts = [.. meal.Parts.Select(p => new PartRow
        {
            Kind = (int)p.Kind, Word = p.Word, Many = p.PickMany, AtLeast = p.AtLeast > 0 ? p.AtLeast : null, AtMost = p.AtMost > 0 ? p.AtMost : null, Required = p.Required, AtTable = p.AtTable, Shared = p.Shared,
            Choices = [.. p.Choices.Select(c => new ChoiceRow { Recipe = c.Line.Meal?.RecipeId ?? "", Title = c.Line.Name, Text = TextOf(c.Line), Usual = c.Usual, CanBuy = c.CanBuy, Buy = c.Line.Meal is { RecipeId.Length: > 0, Make: false } })],
        })],
    };

    /// <summary>A plain line as it's written; of a recipe, only how much one has of it.</summary>
    private static string TextOf(Ingredient line) => line.Meal is { RecipeId.Length: > 0 } ? line.HasQuantity ? AmountText.First(line) : "" : IngredientParser.LineOf(line);

    /// <summary>Carries out the command: true when the form is to be shown again. What was typed to add is added either way.</summary>
    public bool Apply(IReadOnlyDictionary<string, string> titles)
    {
        foreach (var part in Parts)
        {
            if (!string.IsNullOrEmpty(part.NewRecipe) && titles.TryGetValue(part.NewRecipe, out var title) && part.Choices.All(c => c.Recipe != part.NewRecipe))
                part.Choices.Add(new ChoiceRow { Recipe = part.NewRecipe, Title = title, Usual = part.Choices.Count == 0 });
            // Several at once, one on each line.
            foreach (var text in RecipeForm.Lines(part.New ?? "")) part.Choices.Add(new ChoiceRow { Text = text, Usual = part.Choices.Count == 0 });
            (part.New, part.NewRecipe) = (null, null);
            // A line cleared is one taken out.
            part.Choices.RemoveAll(c => string.IsNullOrEmpty(c.Recipe) && string.IsNullOrWhiteSpace(c.Text));
        }

        var command = Command;
        Command = null;
        if (string.IsNullOrEmpty(command)) return false;
        if (command == AddPart)
        {
            var kind = PartKinds.Of((MealPartKind)NewKind);
            if (Parts.Count < SavedMealRules.PartsMax) Parts.Add(new PartRow { Kind = (int)kind.Kind, Many = kind.PickMany, Shared = kind.Shared, Open = true });
        }
        else if (MakingForm.At(command, Drop) is { } gone && gone < Parts.Count) Parts.RemoveAt(gone);
        else if (MakingForm.At(command, Up) is { } up && up > 0 && up < Parts.Count) (Parts[up - 1], Parts[up]) = (Parts[up], Parts[up - 1]);
        else if (MakingForm.At(command, AddTo) is { } to && to < Parts.Count) Parts[to].Open = true;
        else if (command.StartsWith(Out, StringComparison.Ordinal) && command[Out.Length..].Split('.') is [var p, var c] && int.TryParse(p, out var at) && int.TryParse(c, out var which) && at < Parts.Count && which < Parts[at].Choices.Count)
        {
            Parts[at].Choices.RemoveAt(which);
            Parts[at].Open = true;
        }

        return true;
    }

    public SavedMeal ToMeal(string id, int sizeMm)
    {
        var meal = new SavedMeal { Id = id, Revision = Revision ?? "", Name = (Name ?? "").Trim(), OtherNames = { (Others ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) } };
        if (Makes != All)
        {
            var sized = Makes == Sized;
            meal.Several = new MealSeveral { Sized = sized, Count = Count ?? 0, Each = (One ?? "").Trim(), SizeMm = sized ? sizeMm : 0, WrittenMm = sized ? WrittenMm : 0 };
        }

        foreach (var row in Parts)
        {
            var part = new SavedMealPart { Kind = (MealPartKind)row.Kind, Word = (row.Word ?? "").Trim(), PickMany = row.Many, AtLeast = row.Many ? row.AtLeast ?? 0 : 0, AtMost = row.Many ? row.AtMost ?? 0 : 0, Required = row.Required, AtTable = row.AtTable, Shared = meal.Several is not null && row.Shared };
            part.Choices.AddRange(row.Choices.Select(c => c.ToChoice()));
            meal.Parts.Add(part);
        }

        return meal;
    }
}

public sealed class PartRow
{
    public int Kind { get; set; }
    public string? Word { get; set; }
    public bool Many { get; set; }
    public int? AtLeast { get; set; }
    public int? AtMost { get; set; }
    public bool Required { get; set; }
    public bool AtTable { get; set; }
    public bool Shared { get; set; }
    public List<ChoiceRow> Choices { get; set => field = value ?? []; } = [];
    public string? New { get; set; }
    public string? NewRecipe { get; set; }
    public bool Open { get; set; }
}

public sealed class ChoiceRow
{
    /// <summary>The recipe it is, or empty for something plain.</summary>
    public string? Recipe { get; set; }
    public string? Title { get; set; }
    /// <summary>A plain line, or how much one has of the recipe.</summary>
    public string? Text { get; set; }
    public bool Usual { get; set; }
    public bool CanBuy { get; set; }
    /// <summary>Usually bought rather than made.</summary>
    public bool Buy { get; set; }

    public SavedMealChoice ToChoice()
    {
        if (string.IsNullOrEmpty(Recipe)) return new() { Line = IngredientParser.Parse((Text ?? "").Trim()), Usual = Usual };
        var line = string.IsNullOrWhiteSpace(Text) ? new Ingredient() : IngredientParser.Parse($"{Text.Trim()} x");
        (line.Name, line.Note, line.OriginalText) = (Title ?? "", "", "");
        line.Meal = new MealLine { RecipeId = Recipe, Make = !Buy };
        return new() { Line = line, Usual = Usual, CanBuy = CanBuy || Buy };
    }
}
