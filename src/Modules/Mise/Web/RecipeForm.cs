using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>
/// The edit form's shape: ingredients and tags as text (one per line, tags by comma), and the method as rows, each
/// with its own timer rule. The add, move and delete buttons post <see cref="Command"/> with the rest of the form;
/// <see cref="ApplyCommand"/> carries it out, so a row's timer travels with the row.
/// </summary>
public sealed class RecipeForm
{
    [Required(ErrorMessage = "A recipe needs a title."), StringLength(200)]
    public string Title { get; set; } = "";
    [StringLength(4000)]
    public string Description { get; set; } = "";
    [Range(1, 100, ErrorMessage = "Servings must be between 1 and 100.")]
    public int Servings { get; set; } = 4;
    [Range(0, 10_000)]
    public int PrepMinutes { get; set; }
    [Range(0, 10_000)]
    public int CookMinutes { get; set; }
    [StringLength(2000)]
    public string SourceUrl { get; set; } = "";
    public string IngredientsText { get; set; } = "";
    public List<StepRow> Steps { get; set; } = [];
    public string TagsText { get; set; } = "";
    public string RoastProfileId { get; set; } = "";
    /// <summary>Good for batch cooking: cook once, eat over several days.</summary>
    public bool Batchable { get; set; }
    /// <summary>The part of a meal it usually is (<c>Course</c>'s number); 0 when nobody has said.</summary>
    public int Course { get; set; }
    /// <summary>Whether Start cooking offers a side (<c>SidesOffer</c>'s number); 0 goes by the course.</summary>
    public int SidesOffer { get; set; }
    /// <summary>What it makes ("2", "large tubs"): both blank when it isn't said.</summary>
    [Range(0, 10_000, ErrorMessage = "Say how many it makes, up to 10,000.")]
    public decimal? MakesQuantity { get; set; }
    [StringLength(100)]
    public string MakesUnit { get; set; } = "";
    /// <summary>For a pizza dough, how many bases it makes, and how big each is, as typed in the home's own measure: both blank for anything else.</summary>
    [Range(0, 50, ErrorMessage = "Say how many pizza bases it makes, up to 50.")]
    public int? Bases { get; set; }
    [StringLength(20)]
    public string? BaseSize { get; set; }
    /// <summary>The size it has, kept while what's typed still reads as it: 23 cm is 9 inches, and stays 23.</summary>
    public int BaseMm { get; set; }
    /// <summary>For who's eating or whole batches only (<c>RecipeAmounts</c>'s number); 0 goes by whether it says what it makes.</summary>
    public int Amounts { get; set; }
    /// <summary>What it's mainly made with (<c>Equipment</c>'s number); 0 works it out.</summary>
    public int Equipment { get; set; }

    /// <summary>A step command from the button pressed: "add", "up:{i}", "down:{i}", "delete:{i}", "photo:{i}" (the page has kept it by then) or "wait:{i}" (0-based; the long wait its words describe), <see cref="AmountCommand"/>, or <see cref="ChoiceCommand"/> and an ingredient line. Null on Save.</summary>
    public string? Command { get; set; }

    /// <summary>How many photos the step just deleted had: said once, as they stay with the recipe. Never posted.</summary>
    internal int PhotosLoose { get; private set; }

    /// <summary>"Make this a choice": followed by the ingredient line to write as a "Pick one from" group.</summary>
    public const string ChoiceCommand = "choice:";

    /// <summary>"Put it in": <see cref="AmountOf"/>'s amount goes in step <see cref="AmountStep"/>.</summary>
    public const string AmountCommand = "amount";

    /// <summary>The ingredient to put in a step, by the name <see cref="StepText.NameOf"/> gives it.</summary>
    public string? AmountOf { get; set; }
    /// <summary>The step it goes in, from 1.</summary>
    public int? AmountStep { get; set; }

    /// <summary>An empty form for a new recipe: one blank step row.</summary>
    public static RecipeForm New(int serves) => new() { Servings = serves, Steps = [new StepRow()] };

    /// <summary>What's set under Advanced, for its closed line: "Makes 2 large tubs · whole batches only · Ice cream maker".</summary>
    public string AdvancedText(IReadOnlyList<RoastProfile> guides)
    {
        IEnumerable<string?> set =
        [
            MakesQuantity is > 0 and var many ? MakesText.Of(new Recipe { MakesQuantity = (double)many, MakesUnit = MakesUnit ?? "" }, 1) : null,
            Bases is > 0 and var bases ? $"Makes {(bases == 1 ? "1 pizza base" : $"{bases} pizza bases")}" : null,
            (RecipeAmounts)Amounts switch { RecipeAmounts.Batches => "whole batches only", RecipeAmounts.Eaters => "for however many are eating", _ => null },
            EquipmentText.Name((Equipment)Equipment),
            (SidesOffer)SidesOffer switch { Contracts.Recipes.V1.SidesOffer.Yes => "offers a side", Contracts.Recipes.V1.SidesOffer.No => "no side", _ => null },
            guides.FirstOrDefault(g => g.Id == RoastProfileId)?.Name,
        ];
        return string.Join(" · ", set.Where(t => !string.IsNullOrEmpty(t)));
    }

    /// <param name="inches">Whether this home says pizza sizes in inches.</param>
    public static RecipeForm From(Recipe r, bool inches = false)
    {
        var form = new RecipeForm
        {
            Title = r.Title,
            Description = r.Description,
            Servings = r.Servings is >= 1 and <= 100 ? r.Servings : 4,
            PrepMinutes = r.PrepMinutes,
            CookMinutes = r.CookMinutes,
            SourceUrl = r.SourceUrl,
            IngredientsText = IngredientParser.ToText(r.Ingredients),
            TagsText = string.Join(", ", r.Tags),
            RoastProfileId = r.RoastProfileId,
            Batchable = r.Batchable,
            Course = (int)r.Course,
            SidesOffer = (int)r.SidesOffer,
            MakesQuantity = r.MakesQuantity > 0 ? (decimal)r.MakesQuantity : null,
            MakesUnit = r.MakesUnit,
            Bases = r.Bases > 0 ? r.Bases : null,
            BaseSize = r.BaseMm > 0 ? Plans.PizzaSize.Number(r.BaseMm, inches) : null,
            BaseMm = r.BaseMm,
            Amounts = (int)r.Amounts,
            Equipment = (int)r.Equipment,
        };
        // An imported draft (or an old client's recipe) has only the steps strings: they become untimed rows.
        form.Steps.AddRange(r.Method.Count > 0
            ? r.Method.Select((step, i) => StepRow.From(step, i + 1))
            : r.Steps.Select(text => new StepRow { Text = text }));
        form.Steps.Add(new StepRow());
        return form;
    }

    /// <summary>
    /// The ingredients box's lines, trimmed. Blank lines are kept (one for a run of them, none at either end) because a blank
    /// line ends a "Pick from" group.
    /// </summary>
    public static IEnumerable<string> Lines(string text)
    {
        var blank = false;
        var any = false;
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.Length == 0)
            {
                blank = any;
                continue;
            }

            if (blank) yield return "";
            blank = false;
            any = true;
            yield return line;
        }
    }

    /// <summary>
    /// Carries out <see cref="Command"/> and clears it. True when the post was a step command or a choice (re-render, don't save),
    /// false for a save. An index out of range changes nothing. Deleting the only row leaves one blank row.
    /// </summary>
    public bool ApplyCommand()
    {
        var command = Command;
        Command = null;
        if (string.IsNullOrEmpty(command)) return false;
        if (command == "add")
        {
            Steps.Add(new StepRow());
            return true;
        }

        if (command == AmountCommand)
        {
            if (AmountOf is { Length: > 0 } name && AmountStep is { } n && n >= 1 && n <= Steps.Count)
                Steps[n - 1].Text = StepText.Insert(Steps[n - 1].Text, name, IngredientParser.ParseLines(Lines(IngredientsText)));
            AmountOf = null;
            return true;
        }

        if (command.StartsWith(ChoiceCommand, StringComparison.Ordinal))
        {
            IngredientsText = IngredientChoices.Apply(IngredientsText, command[ChoiceCommand.Length..]);
            return true;
        }

        var colon = command.IndexOf(':');
        if (colon < 0) return false;
        var verb = command[..colon];
        if (verb is not ("up" or "down" or "delete" or "wait" or "photo")) return false;
        if (!int.TryParse(command[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var i) || i >= Steps.Count) return true;

        switch (verb)
        {
            case "up" when i > 0:
                (Steps[i - 1], Steps[i]) = (Steps[i], Steps[i - 1]);
                break;
            case "down" when i < Steps.Count - 1:
                (Steps[i], Steps[i + 1]) = (Steps[i + 1], Steps[i]);
                break;
            case "wait" when LongWaitPhrases.In(Steps[i].Text) is { } wait:
                Steps[i].Take(wait);
                break;
            case "delete":
                PhotosLoose = Steps[i].PhotoIds.Count;
                Steps.RemoveAt(i);
                if (Steps.Count == 0) Steps.Add(new StepRow());
                break;
        }
        return true;
    }

    /// <param name="inches">Whether <see cref="BaseSize"/> was typed in inches.</param>
    /// <param name="usualMm">The home's usual size, which typing its number means.</param>
    public Recipe ToRecipe(string id, IEnumerable<Ingredient> parsedIngredients, bool inches = false, int usualMm = 0)
    {
        var r = new Recipe
        {
            Id = id,
            Title = Title.Trim(),
            Description = Description.Trim(),
            Servings = Servings,
            PrepMinutes = PrepMinutes,
            CookMinutes = CookMinutes,
            SourceUrl = SourceUrl.Trim(),
            RoastProfileId = RoastProfileId.Trim(),
            Batchable = Batchable,
            Course = (Course)Course,
            SidesOffer = (SidesOffer)SidesOffer,
            MakesQuantity = (double)(MakesQuantity ?? 0),
            MakesUnit = MakesUnit?.Trim() ?? "",
            Bases = Bases ?? 0,
            // Something that isn't a size goes as one too small, for the API to refuse with its reason.
            BaseMm = string.IsNullOrWhiteSpace(BaseSize) ? 0 : Plans.PizzaSize.Parse(BaseSize, inches, BaseMm, usualMm) ?? 1,
            Amounts = (RecipeAmounts)Amounts,
            Equipment = (Equipment)Equipment,
        };
        r.Ingredients.AddRange(parsedIngredients);
        // Only method is sent: the API fills the steps mirror from it.
        r.Method.AddRange(Steps.Where(s => !string.IsNullOrWhiteSpace(s.Text)).Select(s => s.ToStep()));
        r.Tags.AddRange(TagsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return r;
    }
}

/// <summary>One method step in the editor: its text and timer rule. Fields for other rules are kept while editing and dropped on save.</summary>
public sealed class StepRow
{
    public string Text { get; set; } = "";
    /// <summary>The photos of the step: they go where it goes.</summary>
    public List<string> PhotoIds { get; set => field = value ?? []; } = []; // the form says null for a list it wasn't sent
    /// <summary>Which step of the recipe as it's saved this was when the form was opened, from 1; 0 for a new one. A photo added here is of that step until the form is saved.</summary>
    public int Was { get; set; }
    /// <summary>What that step said, to know it by if somebody else has changed the recipe meanwhile.</summary>
    public string WasText { get; set => field = value ?? ""; } = "";

    /// <summary>Whether a photo can be added to it here: it has words and is in the recipe as it's saved.</summary>
    public bool TakesPhotos => Was > 0 && !string.IsNullOrWhiteSpace(Text);

    /// <summary>Which step of <paramref name="saved"/> this is, from 1; null when that can't be told, or it isn't there.</summary>
    public int? In(Recipe saved)
    {
        if (Was < 1) return null;
        static string Words(string text) => text.ReplaceLineEndings("\n").Trim();
        var same = Enumerable.Range(1, saved.Method.Count).Where(n => Words(saved.Method[n - 1].Text) == Words(WasText)).ToList();
        return same.Contains(Was) ? Was : same.Count == 1 ? same[0] : null;
    }
    public StepTimingKind Rule { get; set; } = StepTimingKind.None;
    /// <summary>Fixed: the timer's minutes. Blank is sent as 0, which the API refuses with the step's number.</summary>
    public int? Minutes { get; set; }
    /// <summary>Per kg: minutes for each kilogram of the weight entered at Start cooking.</summary>
    public double? MinutesPerKg { get; set; }
    /// <summary>Per kg: extra minutes on top.</summary>
    public int? PlusMinutes { get; set; }
    /// <summary>Roast guide: which stage of the guide times this step.</summary>
    public RoastStage Stage { get; set; } = RoastStage.Oven;
    /// <summary>Long wait: how long it's best left, in <see cref="WaitUnit"/>s.</summary>
    public double? Wait { get; set; }
    /// <summary>Long wait: the least and the most it can be; blank is the same as <see cref="Wait"/>.</summary>
    public double? WaitAtLeast { get; set; }
    public double? WaitAtMost { get; set; }
    /// <summary>1440 for days, 60 for hours.</summary>
    public int WaitUnit { get; set; } = 1440;
    public WaitPlace WaitPlace { get; set; } = WaitPlace.Unspecified;
    /// <summary>Long wait: what the steps before it come to, "Make the dough".</summary>
    public string? PartName { get; set; }
    /// <summary>What the step cooks in, for the cook plan's temperature changes. Unspecified is none.</summary>
    public Appliance Appliance { get; set; } = Appliance.Unspecified;
    /// <summary>The appliance's °C for the step. Blank is 0: whatever it is already at. Dropped on save with no appliance.</summary>
    public int? Celsius { get; set; }

    public static StepRow From(RecipeStep step, int was = 0)
    {
        var t = step.Timing ?? new StepTiming();
        var row = new StepRow
        {
            Text = step.Text,
            PhotoIds = [.. step.PhotoIds],
            Was = was,
            WasText = step.Text,
            Appliance = step.Appliance,
            Celsius = step.Appliance != Appliance.Unspecified && step.Celsius > 0 ? step.Celsius : null,
        };
        switch (t.Kind)
        {
            case StepTimingKind.Fixed:
                row.Rule = StepTimingKind.Fixed;
                row.Minutes = t.Minutes;
                break;
            case StepTimingKind.PerKg:
                row.Rule = StepTimingKind.PerKg;
                row.MinutesPerKg = t.MinutesPerKg;
                row.PlusMinutes = t.PlusMinutes;
                break;
            case StepTimingKind.RoastGuide:
                row.Rule = StepTimingKind.RoastGuide;
                row.Stage = t.RoastStage == RoastStage.Unspecified ? RoastStage.Oven : t.RoastStage;
                break;
            case StepTimingKind.LongWait:
                row.Take(t);
                break;
        }
        return row;
    }

    /// <summary>Makes the step this long wait, in days when it's whole days and hours otherwise.</summary>
    public void Take(StepTiming wait)
    {
        var w = LongWait.Of(wait)!;
        Rule = StepTimingKind.LongWait;
        WaitUnit = w.Minutes % 1440 == 0 && w.Shortest % 1440 == 0 && w.Longest % 1440 == 0 ? 1440 : 60;
        Wait = w.Minutes / (double)WaitUnit;
        WaitAtLeast = w.Shortest == w.Minutes ? null : w.Shortest / (double)WaitUnit;
        WaitAtMost = w.Longest == w.Minutes ? null : w.Longest / (double)WaitUnit;
        WaitPlace = wait.WaitPlace;
        if (wait.PartName.Length > 0) PartName = wait.PartName;
    }

    /// <summary>The step as the API takes it: trimmed text, only the chosen rule's fields, and a temperature only with an appliance.</summary>
    public RecipeStep ToStep() => new()
    {
        Text = Text.Trim(),
        PhotoIds = { PhotoIds.Where(id => !string.IsNullOrEmpty(id)) },
        Timing = ToTiming(),
        Appliance = Appliance,
        Celsius = Appliance == Appliance.Unspecified ? 0 : Celsius ?? 0,
    };

    public StepTiming ToTiming() => Rule switch
    {
        StepTimingKind.Fixed => new StepTiming { Kind = StepTimingKind.Fixed, Minutes = Minutes ?? 0 },
        StepTimingKind.PerKg => new StepTiming { Kind = StepTimingKind.PerKg, MinutesPerKg = MinutesPerKg ?? 0, PlusMinutes = PlusMinutes ?? 0 },
        StepTimingKind.RoastGuide => new StepTiming { Kind = StepTimingKind.RoastGuide, RoastStage = Stage == RoastStage.Unspecified ? RoastStage.Oven : Stage },
        StepTimingKind.LongWait => new StepTiming
        {
            Kind = StepTimingKind.LongWait, WaitMinutes = InMinutes(Wait), ShortestMinutes = InMinutes(WaitAtLeast), LongestMinutes = InMinutes(WaitAtMost), WaitPlace = WaitPlace, PartName = PartName?.Trim() ?? "",
        },
        _ => new StepTiming { Kind = StepTimingKind.None },
    };

    /// <summary>A wait in minutes; anything silly comes out as too long, which the API refuses with the step's number.</summary>
    private int InMinutes(double? typed) => typed is > 0 and var n ? (int)Math.Min(Math.Round(n * (WaitUnit == 60 ? 60 : 1440)), LongWait.Most + 1) : 0;
}
