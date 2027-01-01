using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;
using Mise.Server.Recipes;
using Npgsql;

namespace Mise.Server.Plans;

/// <summary>Rules for saved meals. Pure.</summary>
public static class SavedMealRules
{
    public const int NameMax = 80, DishesMax = 12, PartsMax = 12, ChoicesMax = 40, OtherNamesMax = 8;

    /// <summary>Problems with a saved meal, keyed by proto field name; empty when it's fine. Whether the recipes exist is the handler's check.</summary>
    public static Dictionary<string, string> Validate(SavedMeal meal)
    {
        var errors = new Dictionary<string, string>();
        var name = meal.Name.Trim();
        if (name.Length == 0) errors["name"] = "Give the meal a name.";
        else if (name.Length > NameMax) errors["name"] = "Keep the name to 80 characters.";

        if (meal.OtherNames.Count > OtherNamesMax) errors["other_names"] = $"Keep it to {OtherNamesMax} other names.";
        else if (meal.OtherNames.Any(n => n.Trim().Length > NameMax)) errors["other_names"] = "Keep each name to 80 characters.";
        if (meal.Several is { } several)
        {
            if (several.Count is < 0 or > PizzaRules.MadeMax) errors["several"] = $"Make 1 to {PizzaRules.MadeMax}.";
            else if (several.Each.Trim().Length > PizzaRules.EachMax) errors["several"] = $"Keep what one is called to {PizzaRules.EachMax} characters.";
            else if (several.Sized ? several.SizeMm != 0 && !PizzaSize.IsSize(several.SizeMm) : several.SizeMm != 0) errors["several"] = several.Sized ? PizzaRules.SizeProblem : "Only something round has a size.";
            else if (several.WrittenMm != 0 && !PizzaSize.IsSize(several.WrittenMm)) errors["several"] = PizzaRules.SizeProblem;
            else if (meal.Parts.Count == 0) errors["several"] = "Say what each can have.";
        }

        if (meal.Parts.Count > 0)
        {
            if (PartsProblem(meal) is { } problem) errors["parts"] = problem;
            return errors;
        }

        if (meal.Dishes.Count == 0) errors["dishes"] = "Add at least one dish.";
        else if (meal.Dishes.Count > DishesMax) errors["dishes"] = "Keep it to 12 dishes.";
        else if (meal.Dishes.Any(d => d.RecipeId.Length == 0 && d.Title.Trim().Length == 0)) errors["dishes"] = "Each dish needs a recipe or a name.";
        else if (meal.Dishes.Any(d => d.RecipeId.Length == 0 && d.Title.Trim().Length > MealKinds.NoteMax)) errors["dishes"] = "Keep each dish under 200 characters.";
        else if (meal.Dishes.Any(d => !System.Enum.IsDefined(d.Course))) errors["dishes"] = "Choose entrée, main, sauce, side or dessert.";
        return errors;
    }

    private static string? PartsProblem(SavedMeal meal)
    {
        if (meal.Parts.Count > PartsMax) return $"Keep it to {PartsMax} parts.";
        foreach (var part in meal.Parts)
        {
            if (part.Kind == MealPartKind.Unspecified || !System.Enum.IsDefined(part.Kind)) return "Say what each part is.";
            if (part.Word.Trim().Length > MealLines.WordMax) return $"Keep each part's word to {MealLines.WordMax} characters.";
            var word = PartKinds.Word(part.Kind, part.Word, new Dictionary<MealPartKind, string>()).ToLowerInvariant();
            if (part.Choices.Count == 0) return $"Put something in {word}, or take the part off.";
            if (part.Choices.Count > ChoicesMax) return $"Keep {word} to {ChoicesMax} choices.";
            if (part.AtLeast is < 0 or > 30 || part.AtMost is < 0 or > 30 || (part.AtMost > 0 && part.AtLeast > part.AtMost)) return $"Check how many of {word} can be picked.";
            switch (MealLines.Problem(part.Choices.Select(c => c.Line ?? new Ingredient())))
            {
                case MealLines.Wrong.Name when part.Choices.Any(c => string.IsNullOrWhiteSpace(c.Line?.Name) && c.Line?.Meal is not { RecipeId.Length: > 0 }): return $"Everything in {word} needs a name, under 200 characters.";
                case MealLines.Wrong.Amount: return $"The amounts in {word} must be more than 0.";
                case MealLines.Wrong.Part: return "One of those recipes doesn't exist.";
            }

            if (part.Choices.Any(c => c.Line.Meal is { FreezerBatchId.Length: > 0 })) return "A batch in the freezer runs out: choose its recipe, and the batch is offered while there is one.";
        }

        if (meal.Parts.GroupBy(p => (p.Kind, p.Word.Trim().ToLowerInvariant())).FirstOrDefault(g => g.Count() > 1 && g.Any(p => p.Choices.Count > 1 || p.PickMany)) is { } twice)
            return $"There are two parts called {PartKinds.Word(twice.Key.Kind, twice.First().Word, new Dictionary<MealPartKind, string>()).ToLowerInvariant()}. Put them together, or give one a word of its own.";
        if (meal.Several is { Sized: true } && !meal.Parts.Any(p => p.Kind == MealPartKind.Base && p.Shared && p.Choices.Any(c => c.Line.Meal is { RecipeId.Length: > 0 })))
            return "Something round needs a base that's the same for all of them: a recipe that says what bases it makes.";
        return null;
    }

    /// <summary>A fixed meal's dishes as parts with one thing in each.</summary>
    public static IEnumerable<SavedMealPart> PartsOf(IEnumerable<SavedDish> dishes) => dishes.Select(d => new SavedMealPart
    {
        Kind = PartKinds.Of(d.Course), Required = true,
        Choices = { new SavedMealChoice { Usual = true, Line = new Ingredient { Name = d.Title, Meal = new MealLine { Part = PartKinds.Of(d.Course), RecipeId = d.RecipeId, Make = d.RecipeId.Length > 0 } } } },
    });

    /// <summary>Whether there's anything to choose, or anything a dish can't say: otherwise it's kept and planned as its dishes always were.</summary>
    public static bool HasChoices(SavedMeal meal) => meal.Several is not null || meal.Parts.Any(p => p.PickMany || p.Choices.Count > 1 || !p.Required || p.AtTable || p.Word.Trim().Length > 0 || p.Choices.Any(c => !c.Usual || !IsDish(c)));

    // A recipe that's made, or only a name: an amount, a note or "buy it" is more than that.
    private static bool IsDish(SavedMealChoice choice) => choice.Line is { } line && !line.HasQuantity && line.Note.Trim().Length == 0 && (line.Meal is not { RecipeId.Length: > 0 } || (!choice.CanBuy));

    /// <summary>A meal's parts as dishes, when <see cref="HasChoices"/> finds nothing to choose.</summary>
    public static IEnumerable<SavedDish> DishesOf(IEnumerable<SavedMealPart> parts) => parts.SelectMany(p => p.Choices.Select(c => new SavedDish { RecipeId = c.Line.Meal?.RecipeId ?? "", Title = c.Line.Name.Trim(), Course = PartKinds.Of(p.Kind).Course }));

    /// <summary>What the meal is shown as made with: the pizza oven for several with a size, else its first main's, else the first dish's that's known.</summary>
    /// <param name="madeWith">By recipe id.</param>
    public static Equipment ShownEquipment(SavedMeal meal, IReadOnlyDictionary<string, Equipment> madeWith)
    {
        if (meal.Several is { Sized: true }) return Equipment.PizzaOven;
        // A main nobody knows it for stays unknown: a roast isn't shown as its gravy.
        return meal.Dishes.FirstOrDefault(d => d.Course == Course.Main) is { } main ? Of(main) : meal.Dishes.Select(Of).FirstOrDefault(e => e != Equipment.Unspecified);

        Equipment Of(SavedDish dish) => madeWith.GetValueOrDefault(dish.RecipeId);
    }

    /// <summary>The dishes with the one the rest are served with first: the first main, else the first dish.</summary>
    public static IReadOnlyList<T> MainFirst<T>(IReadOnlyList<T> dishes, Func<T, Course> course)
    {
        var main = 0;
        for (var i = dishes.Count - 1; i >= 0; i--)
        {
            if (course(dishes[i]) == Course.Main) main = i;
        }

        return [.. dishes.Skip(main).Take(1), .. dishes.Where((_, i) => i != main)];
    }
}

/// <summary>Hand-written handlers behind the generated <c>SavedMealService</c> base.</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed partial class SavedMealGrpcService(MiseDbContext db, TimeProvider clock, ISettings settings, IAuthorizationService authorization) : SavedMealService.SavedMealServiceBase
{
    /// <summary>Changing one is done in turn.</summary>
    private const string Turn = "mise.saved-meal";

    public override async Task<ListSavedMealsResponse> ListSavedMeals(ListSavedMealsRequest request, ServerCallContext context)
    {
        var meals = await SavedMealReader.ReadAsync(db, settings, context.CancellationToken);
        if (request.RecipeId.Length > 0) meals = [.. meals.Where(m => m.Parts.Any(p => p.Choices.Any(c => c.Line.Meal?.RecipeId == request.RecipeId)))];
        return new ListSavedMealsResponse { SavedMeals = { MealSearch.Find(meals, request.Query) } };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<CreateSavedMealResponse> CreateSavedMeal(CreateSavedMealRequest request, ServerCallContext context)
    {
        var entity = new SavedMealEntity { Id = Guid.CreateVersion7(), Name = "", NameKey = "", CreatedAt = clock.GetUtcNow() };
        db.SavedMeals.Add(entity);
        return new CreateSavedMealResponse { SavedMeal = await ApplyAsync(entity, request.SavedMeal, context.CancellationToken) };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<UpdateSavedMealResponse> UpdateSavedMeal(UpdateSavedMealRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync(Turn, ct);
        var entity = await LoadAsync(request.SavedMeal?.Id, ct);
        if (request.SavedMeal!.Revision.Length > 0 && request.SavedMeal.Revision != SavedMealReader.Revision(entity.UpdatedAt))
            throw RpcErrors.Invalid("revision", "Someone changed this while you had it open. Look at it as it is now, then save again if yours is still right.");
        var saved = await ApplyAsync(entity, request.SavedMeal, ct);
        await tx.CommitAsync(ct);
        return new UpdateSavedMealResponse { SavedMeal = saved };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<DeleteSavedMealResponse> DeleteSavedMeal(DeleteSavedMealRequest request, ServerCallContext context)
    {
        var id = Guid.TryParse(request.Id, out var guid) ? guid : throw RpcErrors.NotFound("Saved meal");
        if (await db.SavedMeals.Where(m => m.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw RpcErrors.NotFound("Saved meal");
        return new DeleteSavedMealResponse();
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<AddSavedMealChoiceResponse> AddSavedMealChoice(AddSavedMealChoiceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (request.Choice?.Line is not { } line) throw RpcErrors.Invalid("choice", "Say what to add.");
        if (request.Kind == MealPartKind.Unspecified || !System.Enum.IsDefined(request.Kind)) throw RpcErrors.Invalid("kind", "Say which part it's for.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // One at a time: two people adding to one meal both get theirs in.
        await db.TakeTurnAsync(Turn, ct);
        var entity = await LoadAsync(request.Id, ct);
        var meal = (await SavedMealReader.ReadAsync(db, settings, ct)).First(m => m.Id == entity.Id.ToString());
        var part = meal.Parts.FirstOrDefault(p => p.Kind == request.Kind && string.Equals(p.Word.Trim(), request.Word.Trim(), StringComparison.OrdinalIgnoreCase)) ?? meal.Parts.FirstOrDefault(p => p.Kind == request.Kind);
        if (part is null)
        {
            var usual = PartKinds.Of(request.Kind);
            meal.Parts.Add(part = new SavedMealPart { Kind = request.Kind, Word = request.Word.Trim(), PickMany = usual.PickMany, Shared = meal.Several is not null && usual.Shared });
        }

        // The same recipe again, or the same thing by name: a recipe for the guacamole takes the place of the one that's only bought.
        var recipe = line.Meal?.RecipeId ?? "";
        var there = part.Choices.FirstOrDefault(c => recipe.Length > 0 && recipe == c.Line.Meal?.RecipeId)
            ?? part.Choices.FirstOrDefault(c => (recipe.Length == 0 || c.Line.Meal is null or { RecipeId.Length: 0 }) && ShoppingListBuilder.Key(c.Line.Name) == ShoppingListBuilder.Key(line.Name));
        var choice = request.Choice.Clone();
        if (there is not null)
        {
            // What isn't said of it stays as it was.
            if (!choice.HasUsual) choice.Usual = there.Usual;
            if (!choice.HasCanBuy) choice.CanBuy = there.CanBuy;
            if (!choice.Line.HasQuantity && there.Line.HasQuantity)
            {
                (choice.Line.Quantity, choice.Line.Unit, choice.Line.SecondUnit, choice.Line.OriginalText) = (there.Line.Quantity, there.Line.Unit, there.Line.SecondUnit, "");
                if (there.Line.HasSecondQuantity) choice.Line.SecondQuantity = there.Line.SecondQuantity;
            }

            if (choice.Line.Note.Length == 0) choice.Line.Note = there.Line.Note;
            part.Choices[part.Choices.IndexOf(there)] = choice;
        }
        else part.Choices.Add(choice);
        var saved = await ApplyAsync(entity, meal, ct);
        await tx.CommitAsync(ct);
        return new AddSavedMealChoiceResponse { SavedMeal = saved };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<JoinSavedMealsResponse> JoinSavedMeals(JoinSavedMealsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        List<string> ids = [.. request.Ids.Distinct(StringComparer.Ordinal)];
        if (ids.Count is < 2 or > JoinMeals.Most) throw RpcErrors.Invalid("ids", $"Choose 2 to {JoinMeals.Most} meals.");
        var all = (await SavedMealReader.ReadAsync(db, settings, ct)).ToDictionary(m => m.Id, StringComparer.Ordinal);
        if (ids.Any(id => !all.ContainsKey(id))) throw RpcErrors.Invalid("ids", "One of those meals isn't there any more.");
        List<SavedMeal> meals = [.. ids.Select(id => all[id])];
        if (meals.Any(m => m.Several is not null)) throw RpcErrors.Invalid("ids", "A meal that makes several has its kinds already: add to those.");
        var joined = JoinMeals.Join(meals, request.Name);
        var errors = SavedMealRules.Validate(joined);
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        if (request.Preview)
        {
            SavedMealReader.Finish(joined, PartKinds.Words(settings.Get(MiseSettings.PartWords)));
            joined.Id = "";
            return new JoinSavedMealsResponse { SavedMeal = joined };
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        List<Guid> others = [.. ids.Skip(1).Select(Guid.Parse)];
        await db.SavedMeals.Where(m => others.Contains(m.Id)).ExecuteDeleteAsync(ct);
        var saved = await ApplyAsync(await LoadAsync(ids[0], ct), joined, ct);
        await tx.CommitAsync(ct);
        return new JoinSavedMealsResponse { SavedMeal = saved };
    }

    private async Task<SavedMealEntity> LoadAsync(string? id, CancellationToken ct)
    {
        var guid = Guid.TryParse(id, out var parsed) ? parsed : throw RpcErrors.NotFound("Saved meal");
        return await db.SavedMeals.Include(m => m.Dishes).Include(m => m.Parts).ThenInclude(p => p.Choices).AsSplitQuery().FirstOrDefaultAsync(m => m.Id == guid, ct) ?? throw RpcErrors.NotFound("Saved meal");
    }

    private async Task<SavedMeal> ApplyAsync(SavedMealEntity entity, SavedMeal? input, CancellationToken ct)
    {
        if (input is null) throw RpcErrors.Invalid("saved_meal", "A meal is required.");
        input = input.Clone();
        var keepsParts = input.Parts.Count == 0 && entity.Parts.Count > 0;
        if (keepsParts)
        {
            // Sent by something that only knows dishes. Its name can change; what's in it is the parts' to say.
            static IEnumerable<string> Things(IEnumerable<(string Recipe, string Title)> dishes) => dishes.Select(d => d.Recipe.Length > 0 ? d.Recipe : d.Title.Trim()).Order(StringComparer.Ordinal);
            if (input.Dishes.Count > 0 && !Things(input.Dishes.Select(d => (d.RecipeId, d.Title))).SequenceEqual(Things(entity.Dishes.Select(d => (d.RecipeId?.ToString() ?? "", d.Title)))))
                throw RpcErrors.Invalid("dishes", "This meal has parts to choose from: change those.");
            input.Dishes.Clear();
            input.Dishes.AddRange(entity.Dishes.OrderBy(d => d.Position).Select(d => new SavedDish { RecipeId = d.RecipeId?.ToString() ?? "", Title = d.Title, Course = (Course)d.Course }));
            input.Several = null;
        }

        var errors = SavedMealRules.Validate(input);
        // Nothing to choose: it's its dishes, and is changed and planned as those always were.
        if (errors.Count == 0 && input.Parts.Count > 0 && !SavedMealRules.HasChoices(input))
        {
            List<SavedDish> only = [.. SavedMealRules.DishesOf(input.Parts)];
            input.Parts.Clear();
            input.Dishes.Clear();
            input.Dishes.AddRange(only);
        }

        var name = input.Name.Trim();
        var key = TakeawayRules.NameKey(name);
        if (!errors.ContainsKey("name") && await db.SavedMeals.AnyAsync(m => m.NameKey == key && m.Id != entity.Id, ct)) errors["name"] = Duplicate(name);

        var ids = input.Dishes.Select(d => d.RecipeId).Concat(input.Parts.SelectMany(p => p.Choices).Select(c => c.Line?.Meal?.RecipeId ?? "")).Where(id => id.Length > 0).Select(id => Guid.TryParse(id, out var guid) ? guid : Guid.Empty).Distinct().ToList();
        var recipes = await db.Recipes.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.Title, r.Bases }).ToDictionaryAsync(r => r.Id, ct);
        if (recipes.Count < ids.Count) errors.TryAdd(input.Parts.Count > 0 ? "parts" : "dishes", "One of those recipes doesn't exist.");
        else if (input.Several is { Sized: true } && !errors.ContainsKey("parts")
            && input.Parts.Where(p => p.Kind == MealPartKind.Base && p.Shared).SelectMany(p => p.Choices).FirstOrDefault(c => c.Line.Meal is not { RecipeId.Length: > 0 } m || recipes[Guid.Parse(m.RecipeId)].Bases == 0) is { } not)
            errors["parts"] = not.Line.Meal is { RecipeId.Length: > 0 } of ? $"{recipes[Guid.Parse(of.RecipeId)].Title} doesn't say what bases it makes. Edit it, and say so under Advanced." : "What's underneath has to be a recipe that says what bases it makes.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        entity.Name = name;
        entity.NameKey = key;
        // Never the same twice: it says which state this is.
        entity.UpdatedAt = clock.GetUtcNow() is var at && at.UtcTicks / TimeSpan.TicksPerMicrosecond > entity.UpdatedAt.UtcTicks / TimeSpan.TicksPerMicrosecond ? at : entity.UpdatedAt.AddMicroseconds(1);
        if (!keepsParts)
        {
            entity.OtherNames = [.. input.OtherNames.Select(n => n.Trim()).Where(n => n.Length > 0).DistinctBy(TakeawayRules.NameKey)];
            // Kept so that the home's usual size changing changes no amount.
            var several = input.Several;
            (entity.Several, entity.SeveralCount, entity.Sized, entity.SizeMm, entity.Each) = (several is not null, several?.Count ?? 0, several?.Sized ?? false, several?.SizeMm ?? 0, several?.Each.Trim() ?? "");
            entity.WrittenMm = several is not { Sized: true } ? 0 : several.WrittenMm > 0 ? several.WrittenMm : several.SizeMm > 0 ? several.SizeMm : settings.Get(MiseSettings.PizzaSize);
            db.SavedMealParts.RemoveRange(entity.Parts);
            entity.Parts.Clear();
            // Fixed dishes stay as they always were; parts are only kept where there's something to choose.
            foreach (var (part, n) in input.Parts.Select((p, n) => (p, n)))
            {
                db.SavedMealParts.Add(new SavedMealPartEntity
                {
                    Id = Guid.CreateVersion7(), SavedMealId = entity.Id, Position = (short)n, Kind = (short)part.Kind, Word = part.Word.Trim(), PickMany = part.PickMany, Required = part.Required,
                    AtLeast = part.PickMany ? part.AtLeast : 0, AtMost = part.PickMany ? part.AtMost : 0, AtTable = part.AtTable, Shared = part.Shared,
                    Choices = [.. part.Choices.Select((choice, c) =>
                    {
                        var row = MealLines.Fill(new SavedMealChoiceEntity { Name = "" }, choice.Line, c);
                        // Its part is the one it's in, and a recipe goes by its title until somebody writes another name.
                        (row.Part, row.Word, row.AtTable, row.Usual, row.CanBuy) = ((short)part.Kind, "", false, choice.Usual, choice.CanBuy && row.RecipeId is not null);
                        if (row.RecipeId is { } id && (row.Name.Length == 0 || row.Name == recipes[id].Title)) row.Name = recipes[id].Title;
                        if (row.RecipeId is not null && !choice.CanBuy) row.Make = true;
                        return row;
                    })],
                });
            }

            db.SavedMealDishes.RemoveRange(entity.Dishes);
            entity.Dishes.Clear();
            IEnumerable<SavedDish> dishes = input.Parts.Count == 0 ? input.Dishes : SavedMealReader.DishesOf(input, name);
            foreach (var (dish, position) in dishes.Select((d, i) => (d, i)))
            {
                Guid? recipeId = dish.RecipeId.Length > 0 ? Guid.Parse(dish.RecipeId) : null;
                db.SavedMealDishes.Add(new SavedMealDishEntity
                {
                    Id = Guid.CreateVersion7(), SavedMealId = entity.Id, Position = (short)position, RecipeId = recipeId,
                    Title = recipeId is { } id ? recipes[id].Title : dish.Title.Trim(), Course = (short)dish.Course,
                });
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw RpcErrors.Invalid("name", Duplicate(name));
        }

        return (await SavedMealReader.ReadAsync(db, settings, ct, entity.Id)).Single();
    }

    private static string Duplicate(string name) => $"You already have a meal called {name}.";
}

/// <summary>Saved meals as the API gives them: their parts, what's in the freezer for them, and their ready-made kinds.</summary>
public static class SavedMealReader
{
    public static async Task<IReadOnlyList<SavedMeal>> ReadAsync(MiseDbContext db, ISettings settings, CancellationToken ct, Guid? only = null)
    {
        var rows = await db.SavedMeals.AsNoTracking().Where(m => only == null || m.Id == only)
            .Include(m => m.Dishes).ThenInclude(d => d.Recipe).Include(m => m.Parts).ThenInclude(p => p.Choices).ThenInclude(c => c.Recipe).AsSplitQuery().ToListAsync(ct);
        List<Guid> recipes = [.. rows.SelectMany(m => m.Parts).SelectMany(p => p.Choices).Where(c => c.RecipeId is not null).Select(c => c.RecipeId!.Value).Distinct()];
        var frozen = (recipes.Count == 0 ? [] : await db.FreezerBatches.AsNoTracking().Where(b => b.Portions > 0 && b.RecipeId != null && recipes.Contains(b.RecipeId.Value)).OrderBy(b => b.FrozenOn).ThenBy(b => b.Id)
            .Select(b => new { b.Id, Recipe = b.RecipeId!.Value, b.Name, b.Portions }).ToListAsync(ct)).ToLookup(b => b.Recipe, b => new FrozenChoice { FreezerBatchId = b.Id.ToString(), Name = b.Name, Portions = b.Portions });
        var kept = rows.Any(m => m.Several || m.Parts.Count > 0) ? await db.Pizzas.AsNoTracking().Where(p => p.EntryId == null && p.SessionId == null).Include(p => p.Toppings).ToListAsync(ct) : [];
        var made = await FavouriteMade.ReadAsync(db, kept, ct);
        var words = PartKinds.Words(settings.Get(MiseSettings.PartWords));
        var madeWith = rows.SelectMany(m => m.Dishes.Select(d => d.Recipe).Concat(m.Parts.SelectMany(p => p.Choices).Select(c => c.Recipe))).OfType<RecipeEntity>()
            .DistinctBy(r => r.Id).ToDictionary(r => r.Id.ToString(), RecipeEquipment.Shown, StringComparer.Ordinal);
        return [.. rows.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Select(m =>
        {
            var meal = new SavedMeal { Id = m.Id.ToString(), Name = m.Name, CreateTime = Timestamp.FromDateTimeOffset(m.CreatedAt), Revision = Revision(m.UpdatedAt), OtherNames = { m.OtherNames } };
            if (m.Several) meal.Several = new MealSeveral { Count = m.SeveralCount, Sized = m.Sized, SizeMm = m.SizeMm, WrittenMm = m.WrittenMm, Each = m.Each };
            meal.Dishes.AddRange(m.Dishes.OrderBy(d => d.Position).Select(d => new SavedDish
            {
                RecipeId = d.RecipeId?.ToString() ?? "", Title = d.Recipe?.Title ?? d.Title, Course = (Course)(d.Course != 0 ? d.Course : d.Recipe?.Course ?? 0),
            }));
            meal.Parts.AddRange(m.Parts.OrderBy(p => p.Position).Select(p => new SavedMealPart
            {
                Kind = (MealPartKind)p.Kind, Word = p.Word, PickMany = p.PickMany, AtLeast = p.AtLeast, AtMost = p.AtMost, Required = p.Required, AtTable = p.AtTable, Shared = p.Shared,
                Choices = { p.Choices.OrderBy(c => c.Position).Select(c =>
                {
                    var choice = new SavedMealChoice { Line = MealLines.ToLine(c), Usual = c.Usual, CanBuy = c.CanBuy && c.RecipeId is not null };
                    if (c.RecipeId is { } recipe && !(m.Several && ChosenMeals.Carries((MealPartKind)p.Kind))) choice.Frozen.AddRange(frozen[recipe]);
                    return choice;
                }) },
            }));
            if (m.Several || m.Parts.Count > 0) meal.Kinds.AddRange(kept.Where(k => k.SavedMealId == m.Id || (m.Sized && k.SavedMealId is null)).OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).Select(k => PizzaRules.ToSaved(k, made[k.Id])));
            Finish(meal, words).ShownEquipment = SavedMealRules.ShownEquipment(meal, madeWith);
            return meal;
        })];
    }

    /// <summary>To the microsecond, as it's stored.</summary>
    public static string Revision(DateTimeOffset at) => (at.UtcTicks / TimeSpan.TicksPerMicrosecond).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Fills in what's only ever given out.</summary>
    public static SavedMeal Finish(SavedMeal meal, IReadOnlyDictionary<MealPartKind, string> words)
    {
        if (meal.Parts.Count == 0) meal.Parts.AddRange(SavedMealRules.PartsOf(meal.Dishes));
        foreach (var part in meal.Parts)
        {
            part.ShownWord = PartKinds.Word(part.Kind, part.Word, words);
            foreach (var choice in part.Choices) choice.Line.Meal ??= new MealLine { Part = part.Kind };
        }

        meal.HasChoices = SavedMealRules.HasChoices(meal);
        if (meal.Several is { } several) several.EachMany = PizzaRules.Many(PizzaRules.One(ChosenMeals.EachOf(several)));
        if (meal.Dishes.Count == 0) meal.Dishes.AddRange(DishesOf(meal, meal.Name));
        return meal;
    }

    /// <summary>What a meal of parts is to something that only knows dishes: the recipes that are its usual choices, or its name.</summary>
    public static IReadOnlyList<SavedDish> DishesOf(SavedMeal meal, string name)
    {
        List<SavedDish> dishes = [.. meal.Parts.SelectMany(p => p.Choices.Where(c => c.Usual && c.Line.Meal is { RecipeId.Length: > 0 } of && (of.Make || !c.CanBuy)).Take(p.PickMany ? SavedMealRules.DishesMax : 1)
            .Select(c => new SavedDish { RecipeId = c.Line.Meal.RecipeId, Title = c.Line.Name, Course = PartKinds.Of(p.Kind).Course })).DistinctBy(d => d.RecipeId).Take(SavedMealRules.DishesMax)];
        return dishes.Count > 0 ? dishes : [new SavedDish { Title = name, Course = Course.Main }];
    }
}
