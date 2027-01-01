using System.Globalization;
using Google.Protobuf;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>One thing a part can be, as its chip shows it.</summary>
/// <param name="Line">What's posted when it's ticked.</param>
/// <param name="Choice">The meal's own choice it is; null for something added just for this time.</param>
public sealed record PartChoice(Ingredient Line, bool Ticked, SavedMealChoice? Choice)
{
    public string Id => MealPick.Id(Line);
    public string Value => MealPick.Pack(Line);
}

/// <summary>A recipe that can be made for the meal and has something to say about it: what's picked from it, or how well done it is.</summary>
public sealed record MadeChoice(Recipe Recipe, RoastProfile? Guide, IngredientPicks? Picks, Doneness Doneness, Doneness Liked)
{
    public IReadOnlyList<(string Group, IReadOnlyList<Ingredient> Lines)> Groups => IngredientPicking.Groups(Recipe.Ingredients);
    public bool Picked(Ingredient line) => IngredientPicking.Uses(line, Recipe.Ingredients, Picks);
    /// <summary>"{recipe id}:{what}", as its boxes post.</summary>
    public string Value(string what) => $"{Recipe.Id}:{what}";

    /// <summary>What can be said of a choice: nothing when it isn't made, is from the freezer, or has nothing to pick and no guide.</summary>
    /// <param name="recipes">Those there are to choose, by id, with their lines.</param>
    public static MadeChoice? Of(Ingredient line, MealForm form, IReadOnlyDictionary<string, Recipe> recipes, IReadOnlyDictionary<string, RoastProfile> guides, Doneness liked)
    {
        if (!MealLines.IsMade(line) || !recipes.TryGetValue(line.Meal.RecipeId, out var recipe)) return null;
        var guide = guides.GetValueOrDefault(recipe.RoastProfileId);
        if (!IngredientPicking.HasGroups(recipe.Ingredients) && guide is not { Timings.Count: > 1 }) return null;
        return new MadeChoice(recipe, guide, form.PicksOf(recipe.Id), form.DonenessOf(recipe.Id), liked);
    }
}

/// <summary>A chosen line as a tick box posts it. Pure.</summary>
public static class MealPick
{
    public static string Pack(Ingredient line) => Convert.ToBase64String(line.ToByteArray()).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static Ingredient? Unpack(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        var text = value.Replace('-', '+').Replace('_', '/');
        try
        {
            var line = Ingredient.Parser.ParseFrom(Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '=')));
            return string.IsNullOrWhiteSpace(line.Name) ? null : line;
        }
        catch (Exception e) when (e is FormatException or InvalidProtocolBufferException)
        {
            return null;
        }
    }

    /// <summary>The same for the same thing in the same part, however much of it and whether it's made or bought.</summary>
    public static string Id(Ingredient line)
    {
        var hash = 2166136261u;
        foreach (var c in $"{(int)PartKinds.Of(line.Meal?.Part ?? 0).Kind}|{(line.Meal?.Word ?? "").Trim().ToLowerInvariant()}|{Thing(line)}") hash = (hash ^ c) * 16777619u;
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    /// <summary>What it is, whichever part it's in.</summary>
    public static string Thing(Ingredient line) => line.Meal?.RecipeId is { Length: > 0 } recipe ? recipe : ShoppingListBuilder.Key(line.Name);
}

/// <summary>
/// The fields of the page that plans a meal with parts (ADR-0017), posted whole each time as the pizza page's are. What's ticked travels as the
/// lines themselves (<see cref="MealPick"/>), so nothing is lost if the meal is changed meanwhile. Pure.
/// </summary>
public sealed class MealForm : MakingForm
{
    /// <summary>What it'll be called on the plan, so that pressing Plan twice plans it once.</summary>
    public string? PlanId { get; set; }
    /// <summary>What's ticked for everyone.</summary>
    public string[] Pick { get; set => field = value ?? []; } = [];
    /// <summary>Something else, typed, and the part it's for.</summary>
    public string? New { get; set; }
    public int NewPart { get; set; }
    /// <summary>The recipes something was said of (<see cref="MadeChoice"/>), what's picked from them and how well done they are, each "{recipe id}:{what}".</summary>
    public string[] MadePosted { get; set => field = value ?? []; } = [];
    public string[] MadePick { get; set => field = value ?? []; } = [];
    public string[] MadeDone { get; set => field = value ?? []; } = [];
    public List<MealKindRow> Kinds { get; set => field = value ?? []; } = [];
    public int? Servings { get; set; }
    public int? Extra { get; set; }
    public string[] Eaters { get; set => field = value ?? []; } = [];
    public string? EatersDefault { get; set; }
    /// <summary>The card whose choices are open, when one was just added or changed.</summary>
    public int? Open { get; set; }

    /// <summary>Another of a ready-made kind, by its name's key.</summary>
    public const string Ready = "ready:";
    /// <summary>"do:{card, or all}:{id}:{what}", about one ticked line.</summary>
    public const string Do = "do:", TakeNew = "new:";
    /// <summary>Keeps all of it by the name typed, for a meal that's the same for everyone.</summary>
    public const string KeepAll = "keepall";
    public string? KeepName { get; set; }
    public const string Everyone = "all";
    public const string Little = "little", Usual = "usual", More = "more", Make = "make", Buy = "buy", Off = "off", KeepChoice = "choice", Frozen = "batch-";

    public override int Chosen => Kinds.Sum(k => Math.Max(0, k.Count ?? 1));

    public IEnumerable<Ingredient> Lines => Pick.Select(MealPick.Unpack).OfType<Ingredient>();

    /// <summary>The parts that are the same for everyone, and those chosen for each of several.</summary>
    public static IReadOnlyList<SavedMealPart> ForAll(SavedMeal meal) => [.. meal.Parts.Where(p => meal.Several is null || p.Shared)];
    public static IReadOnlyList<SavedMealPart> ForEach(SavedMeal meal) => meal.Several is null ? [] : [.. meal.Parts.Where(p => !p.Shared)];

    /// <summary>The form with <paramref name="chosen"/> ticked.</summary>
    public static MealForm From(MealChosen chosen, SavedMeal meal, string size, string? date, MealSlot slot) => new()
    {
        Date = date ?? "", Slot = (int)slot, Size = size, Total = chosen.Several?.Pizzas.Sum(p => p.Count) is > 0 and var made ? made : meal.Several is { Count: > 0 } several ? several.Count : null,
        Tonight = chosen.Several is { HasTonight: true } t ? t.Tonight : null,
        Pick = [.. chosen.Lines.Select(l => MealPick.Pack(Placed(l, ForAll(meal))))],
        Kinds = [.. (chosen.Several?.Pizzas ?? []).Select(p => new MealKindRow { Name = p.Name, Count = p.Count, WrittenMm = p.WrittenMm, Pick = [.. p.Toppings.Select(l => MealPick.Pack(Placed(l, ForEach(meal))))] })],
    };

    /// <summary>What's picked from a recipe on this page; null for as it's written.</summary>
    public IngredientPicks? PicksOf(string recipe) => MadePosted.Contains(recipe, StringComparer.Ordinal) ? new IngredientPicks { Names = { Said(MadePick, recipe) } } : null;
    public Doneness DonenessOf(string recipe) => Enum.TryParse<Doneness>(Said(MadeDone, recipe).FirstOrDefault(), out var done) && Enum.IsDefined(done) ? done : Doneness.Unspecified;

    private static IEnumerable<string> Said(string[] posted, string recipe) => posted.Where(p => p.StartsWith(recipe + ":", StringComparison.Ordinal)).Select(p => p[(recipe.Length + 1)..]);

    /// <summary>Begins with what's been said of the recipes already: last time's, or a planned meal's.</summary>
    public void Say(IEnumerable<MadeRecipe> made)
    {
        foreach (var m in made)
        {
            if (m.Picks is not null) (MadePosted, MadePick) = ([.. MadePosted, m.RecipeId], [.. MadePick, .. m.Picks.Names.Select(n => $"{m.RecipeId}:{n}")]);
            if (m.Doneness != Doneness.Unspecified) MadeDone = [.. MadeDone, $"{m.RecipeId}:{m.Doneness}"];
        }
    }

    /// <summary>Begins with what a favourite says of its recipes, and nothing else: the rest are as usual.</summary>
    public void SayOnly(SavedPizza kept)
    {
        (MadePosted, MadePick, MadeDone) = ([], [], []);
        Say(kept.Made.Select(m => new MadeRecipe { RecipeId = m.RecipeId, Picks = m.Picks, Doneness = m.Doneness }));
    }

    /// <summary>Whether what's ticked, and said of what's made, is this favourite.</summary>
    public bool Is(SavedPizza kept, IEnumerable<Recipe> recipes) => ChosenMeals.SameLines(kept.Toppings, Lines) && recipes.Where(r => Lines.Any(l => MealLines.IsMade(l) && l.Meal.RecipeId == r.Id)).All(r =>
        kept.Made.FirstOrDefault(m => m.RecipeId == r.Id) is var said && IngredientPicking.Same(r.Ingredients, PicksOf(r.Id), said?.Picks) && DonenessOf(r.Id) == (said?.Doneness ?? Doneness.Unspecified));

    /// <summary>What a favourite keeps of how <paramref name="lines"/> are made: only what isn't as usual.</summary>
    public IEnumerable<FavouriteRecipe> ToKeep(IEnumerable<Ingredient> lines, IEnumerable<Recipe> recipes) =>
        Made(lines, recipes, []).Select(m => new FavouriteRecipe { RecipeId = m.RecipeId, Picks = m.Picks, Doneness = m.Doneness });

    /// <summary>What to send of it: for each recipe that's made, only what isn't how it's written, or how it's planned already.</summary>
    /// <param name="recipes">The recipes, with their lines.</param>
    /// <param name="planned">The planned meal and its dishes, when that's what is being changed.</param>
    public IReadOnlyList<MadeRecipe> Made(IEnumerable<Recipe> recipes, IReadOnlyList<MealEntry> planned) => Made(Lines, recipes, planned);

    private IReadOnlyList<MadeRecipe> Made(IEnumerable<Ingredient> lines, IEnumerable<Recipe> recipes, IReadOnlyList<MealEntry> planned)
    {
        var making = lines.Where(MealLines.IsMade).Select(l => l.Meal.RecipeId).ToHashSet(StringComparer.Ordinal);
        List<MadeRecipe> made = [];
        foreach (var recipe in recipes.Where(r => making.Contains(r.Id) && MadePosted.Contains(r.Id, StringComparer.Ordinal)))
        {
            var was = planned.FirstOrDefault(e => e.RecipeId == recipe.Id);
            var (picks, done) = (PicksOf(recipe.Id), DonenessOf(recipe.Id));
            var one = new MadeRecipe { RecipeId = recipe.Id };
            if (!IngredientPicking.Same(recipe.Ingredients, picks, was?.Picks)) one.Picks = IngredientPicking.Resolve(recipe.Ingredients, picks);
            if (done != (was?.Doneness ?? Doneness.Unspecified)) (one.Doneness, one.UsualDoneness) = (done, done == Doneness.Unspecified);
            if (one.Picks is not null || one.Doneness != Doneness.Unspecified || one.UsualDoneness) made.Add(one);
        }

        return made;
    }

    /// <summary>Ticks <paramref name="recipe"/> as the meal's main, when that's one of its choices, in place of what was.</summary>
    public void StartWith(string recipe, SavedMeal meal)
    {
        if (ForAll(meal).FirstOrDefault(p => p.Kind == MealPartKind.Main && p.Choices.Any(c => c.Line.Meal?.RecipeId == recipe)) is not { } part) return;
        var line = ChosenMeals.Line(part, part.Choices.First(c => c.Line.Meal?.RecipeId == recipe));
        Pick = [.. Pick.Where(p => MealPick.Unpack(p) is { } l && !(ChosenMeals.IsIn(l, part) && (!part.PickMany || MealPick.Thing(l) == recipe))), MealPick.Pack(line)];
    }

    /// <summary>A line as it's kept to have again: what came out of the freezer this time is made the next.</summary>
    public static Ingredient Fresh(Ingredient line)
    {
        if (line.Meal is not { FreezerBatchId.Length: > 0 }) return line;
        var fresh = line.Clone();
        (fresh.Meal.FreezerBatchId, fresh.Meal.Make) = ("", fresh.Meal.RecipeId.Length > 0);
        return fresh;
    }

    /// <summary>A line in the part it's for: one that says only what kind goes in the first of that kind, whatever that one is called here.</summary>
    private static Ingredient Placed(Ingredient line, IReadOnlyList<SavedMealPart> parts)
    {
        line = line.Clone();
        if (parts.Any(p => ChosenMeals.IsIn(line, p)) || parts.FirstOrDefault(p => p.Kind == PartKinds.Of(line.Meal?.Part ?? 0).Kind) is not { } part) return line;
        line.Meal ??= new MealLine();
        (line.Meal.Part, line.Meal.Word) = (part.Kind, part.Word);
        return line;
    }

    /// <summary>A part's choices as they're offered: what's in the pantry first, then the rest in the meal's order, and last what was added for this time.</summary>
    /// <param name="times">How much more one has than the choices say, by area, when it's written for another size.</param>
    public static IReadOnlyList<PartChoice> Offer(SavedMealPart part, IReadOnlyList<Ingredient> ticked, Func<Ingredient, bool> have, double times = 1)
    {
        var mine = ticked.Where(l => ChosenMeals.IsIn(l, part)).ToList();
        List<PartChoice> own = [.. part.Choices.Select(c =>
        {
            var line = Sized(ChosenMeals.Line(part, c), times);
            return mine.FirstOrDefault(l => MealPick.Thing(l) == MealPick.Thing(line)) is { } there ? new PartChoice(there, true, c) : new PartChoice(line, false, c);
        })];
        return [.. own.OrderBy(c => !have(c.Line)), .. mine.Where(l => own.All(c => MealPick.Thing(c.Line) != MealPick.Thing(l))).Select(l => new PartChoice(l, true, null))];
    }

    /// <summary>What's ticked that no part of the meal is for: a saved pizza's garnish, for a meal that has none.</summary>
    public static IReadOnlyList<Ingredient> Besides(IReadOnlyList<SavedMealPart> parts, IReadOnlyList<Ingredient> ticked) => [.. ticked.Where(l => !parts.Any(p => ChosenMeals.IsIn(l, p)))];

    /// <summary>An amount for another size, to what a scale shows.</summary>
    private static Ingredient Sized(Ingredient line, double times)
    {
        if (!line.HasQuantity || Math.Abs(times - 1) < 0.01) return line;
        var much = line.Quantity * times;
        line.Quantity = much >= 20 ? Math.Round(much / 5) * 5 : much >= 3 ? Math.Round(much) : Math.Max(0.25, Math.Round(much * 4) / 4);
        (line.OriginalText, line.SecondUnit) = ("", "");
        line.ClearSecondQuantity();
        return line;
    }

    /// <summary>
    /// Carries out the command. True when only the form changed, so show it again; false for a save, and for <c>Vote</c>, <c>Keep</c> and keeping a
    /// choice, which are the page's to do and stay in <c>Command</c>.
    /// </summary>
    /// <param name="recipes">The household's recipes by title: something typed that's one of them is that recipe.</param>
    public bool Apply(SavedMeal meal, IReadOnlyDictionary<string, string> recipes, int latest, int that)
    {
        Take(meal, recipes);
        if (string.IsNullOrEmpty(Command)) return false;
        var command = Command;
        if (command == Look || command.StartsWith(TakeNew, StringComparison.Ordinal))
        {
            if (At(command, TakeNew) is { } card) Open = card;
            return Done();
        }

        if (command == Add)
        {
            if (Kinds.Count < PizzaRules.KindsMax)
            {
                Kinds.Add(new MealKindRow { Count = 1, WrittenMm = meal.Several?.WrittenMm ?? 0 });
                Open = Kinds.Count - 1;
            }

            return Done();
        }

        if (command == MakeChosen)
        {
            Total = Math.Max(1, Chosen);
            return Done();
        }

        if (ApplyLater(command, latest, that)) return Done();
        if (command.StartsWith(Ready, StringComparison.Ordinal))
        {
            if (meal.Kinds.FirstOrDefault(k => PizzaRules.Key(k.Name) == command[Ready.Length..]) is { } kind)
            {
                if (meal.Several is null)
                {
                    Pick = [.. kind.Toppings.Select(l => MealPick.Pack(Placed(l, ForAll(meal))))];
                    SayOnly(kind);
                }
                else Put(kind, meal);
            }

            return Done();
        }

        if (At(command, Remove) is { } gone)
        {
            if (gone < Kinds.Count) Kinds.RemoveAt(gone);
            Open = null;
            return Done();
        }

        if (!command.StartsWith(Do, StringComparison.Ordinal) || command.EndsWith(":" + KeepChoice, StringComparison.Ordinal)) return false;
        if (About(command) is { } about)
        {
            Change(about.Card, about.Line, about.What, meal);
            Open = about.Card;
        }

        return Done();
    }

    /// <summary>The card, line and verb of a "do:" command; null when what it's about isn't ticked any more.</summary>
    public (int? Card, Ingredient Line, string What)? About(string? command)
    {
        if (command?.Split(':') is not ["do", var where, var id, var what]) return null;
        int? card = int.TryParse(where, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        if (card is { } at && at >= Kinds.Count) return null;
        var line = (card is { } k ? Kinds[k].Lines : Lines).FirstOrDefault(l => MealPick.Id(l) == id);
        return line is null ? null : (card, line, what);
    }

    private void Change(int? card, Ingredient line, string what, SavedMeal meal)
    {
        var picks = card is { } n ? Kinds[n].Pick : Pick;
        var at = Array.FindIndex(picks, p => MealPick.Unpack(p) is { } l && MealPick.Id(l) == MealPick.Id(line));
        if (at < 0) return;
        if (what == Off)
        {
            picks = [.. picks.Where((_, i) => i != at)];
            if (card is { } c) Kinds[c].Pick = picks;
            else Pick = picks;
            return;
        }

        line = line.Clone();
        if (what is Little or Usual or More && UsualOf(line, meal, card) is { HasQuantity: true } usual)
        {
            line.Quantity = Math.Round(usual.Quantity * (what == Little ? 0.5 : what == More ? 1.5 : 1), 3);
            (line.Unit, line.OriginalText, line.SecondUnit) = (usual.Unit, "", "");
            line.ClearSecondQuantity();
        }
        else if (line.Meal is { RecipeId.Length: > 0 })
        {
            (line.Meal.Make, line.Meal.FreezerBatchId) = (what == Make, what.StartsWith(Frozen, StringComparison.Ordinal) ? what[Frozen.Length..] : "");
        }

        picks[at] = MealPick.Pack(line);
    }

    /// <summary>The usual amount of something on a card: its ready-made kind's, else the choice's.</summary>
    public Ingredient? UsualOf(Ingredient line, SavedMeal meal, int? card)
    {
        var row = card is { } n && n < Kinds.Count ? Kinds[n] : null;
        var parts = card is null ? ForAll(meal) : ForEach(meal);
        return meal.Kinds.FirstOrDefault(k => row is not null && PizzaRules.Key(k.Name) == PizzaRules.Key(row.Name ?? ""))?.Toppings.FirstOrDefault(t => MealPick.Thing(t) == MealPick.Thing(line))
            ?? parts.Where(p => ChosenMeals.IsIn(line, p)).SelectMany(p => p.Choices).Where(c => MealPick.Thing(c.Line) == MealPick.Thing(line)).Select(c => Sized(c.Line.Clone(), row?.Times(meal) ?? 1)).FirstOrDefault();
    }

    /// <summary>Whether it's <see cref="Little"/>, <see cref="Usual"/> or <see cref="More"/> of it; null when there's no telling.</summary>
    public string? HowMuch(Ingredient line, SavedMeal meal, int? card) => !line.HasQuantity || UsualOf(line, meal, card) is not { HasQuantity: true } usual || usual.Unit != line.Unit ? null
        : Math.Round(line.Quantity / usual.Quantity, 2) switch { 0.5 => Little, 1 => Usual, 1.5 => More, _ => null };

    /// <summary>One more of a ready-made kind: a card of its own, or one more on the card it has.</summary>
    private void Put(SavedPizza kind, SavedMeal meal)
    {
        if (Kinds.FirstOrDefault(k => PizzaRules.Key(k.Name ?? "") == PizzaRules.Key(kind.Name)) is { } there)
        {
            there.Count = (there.Count ?? 0) + 1;
            return;
        }

        Kinds.RemoveAll(k => k.Blank);
        if (Kinds.Count >= PizzaRules.KindsMax) return;
        Kinds.Add(new MealKindRow { Name = kind.Name, Count = 1, WrittenMm = kind.WrittenMm, Pick = [.. kind.Toppings.Select(l => MealPick.Pack(Placed(l, ForEach(meal))))] });
    }

    /// <summary>Whatever was typed beside the chips, ticked with them: one of the meal's choices, one of the recipes, or something plain.</summary>
    private void Take(SavedMeal meal, IReadOnlyDictionary<string, string> recipes)
    {
        (Pick, New) = (Typed(New, NewPart, ForAll(meal), Pick, 1), null);
        foreach (var row in Kinds) (row.Pick, row.New) = (Typed(row.New, row.NewPart, ForEach(meal), row.Pick, row.Times(meal)), null);

        string[] Typed(string? text, int of, IReadOnlyList<SavedMealPart> parts, string[] picks, double times)
        {
            if (string.IsNullOrWhiteSpace(text) || parts.Count == 0) return picks;
            var part = parts[Math.Clamp(of, 0, parts.Count - 1)];
            var line = IngredientParser.Parse(text.Trim());
            if (string.IsNullOrWhiteSpace(line.Name)) return picks;
            line.Meal = new MealLine { Part = part.Kind, Word = part.Word, AtTable = part.AtTable };
            if (part.Choices.FirstOrDefault(c => ShoppingListBuilder.Key(c.Line.Name) == ShoppingListBuilder.Key(line.Name)) is { } own)
            {
                var (quantity, unit) = (line.HasQuantity ? line.Quantity : (double?)null, line.Unit);
                line = Sized(ChosenMeals.Line(part, own), times);
                if (quantity is { } much) (line.Quantity, line.Unit, line.OriginalText) = (much, unit, "");
            }
            else if (recipes.TryGetValue(text.Trim().ToLowerInvariant(), out var recipe))
            {
                line = new Ingredient { Name = text.Trim(), Meal = new MealLine { Part = part.Kind, Word = part.Word, AtTable = part.AtTable, RecipeId = recipe, Make = true } };
            }
            else if (!line.HasQuantity && SaidElsewhere(line, meal) is { } said)
            {
                // As much as it has anywhere else in the meal.
                (line.Quantity, line.Unit, line.OriginalText) = (said.Quantity, said.Unit, "");
            }

            var thing = MealPick.Id(line);
            // Typing one that's there already changes how much; where only one goes, it takes the place of what was there.
            return [.. picks.Where(p => MealPick.Unpack(p) is { } l && MealPick.Id(l) != thing && (part.PickMany || !ChosenMeals.IsIn(l, part))), MealPick.Pack(line)];
        }
    }

    private static Ingredient? SaidElsewhere(Ingredient line, SavedMeal meal) =>
        meal.Kinds.SelectMany(k => k.Toppings).Concat(meal.Parts.SelectMany(p => p.Choices).Select(c => c.Line)).FirstOrDefault(l => l.HasQuantity && MealPick.Thing(l) == MealPick.Thing(line));

    /// <summary>What's chosen, as the API takes it. <paramref name="sizeMm"/> is <c>Size</c> read, or 0 for a meal with none.</summary>
    public MealChosen ToChosen(SavedMeal meal, int sizeMm)
    {
        var chosen = new MealChosen { Lines = { Lines } };
        if (meal.Several is not { } several) return chosen;
        chosen.Several = new MealPizza { SizeMm = several.Sized ? sizeMm : 0, Each = several.Sized ? "" : PizzaRules.One(ChosenMeals.EachOf(several)) };
        if (Tonight is { } tonight) chosen.Several.Tonight = tonight;
        foreach (var (row, n) in Kinds.Select((k, n) => (k, n)))
            chosen.Several.Pizzas.Add(new Pizza { Name = NameOf(row, n, meal), Count = row.Count ?? 1, WrittenMm = several.Sized ? row.WrittenMm : 0, Toppings = { row.Lines } });
        return chosen;
    }

    /// <summary>What a card is called when nobody has said: "Pizza 2".</summary>
    public static string NameOf(MealKindRow row, int n, SavedMeal meal) => row.Name?.Trim() is { Length: > 0 } name ? name : $"{Capital(PizzaRules.One(ChosenMeals.EachOf(meal.Several)))} {n + 1}";

    private static string Capital(string word) => word.Length == 0 ? word : char.ToUpper(word[0], CultureInfo.CurrentCulture) + word[1..];
}

/// <summary>One kind, of a meal that makes several.</summary>
public sealed class MealKindRow
{
    public string? Name { get; set; }
    public int? Count { get; set; }
    /// <summary>The size its amounts are written for.</summary>
    public int WrittenMm { get; set; }
    public string[] Pick { get; set => field = value ?? []; } = [];
    public string? New { get; set; }
    public int NewPart { get; set; }

    public IReadOnlyList<Ingredient> Lines => [.. Pick.Select(MealPick.Unpack).OfType<Ingredient>()];
    public bool Blank => string.IsNullOrWhiteSpace(Name) && Pick.Length == 0;

    /// <summary>How much more one of these has than the meal's choices say: their amounts are for the meal's own size.</summary>
    public double Times(SavedMeal meal) => meal.Several is { Sized: true, WrittenMm: > 0 } s && WrittenMm > 0 ? PizzaAmounts.ToppingScale(WrittenMm, s.WrittenMm) : 1;
}
