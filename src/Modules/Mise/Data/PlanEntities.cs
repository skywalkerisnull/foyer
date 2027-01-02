namespace Mise.Server.Data;

public sealed class MealEntryEntity
{
    public Guid Id { get; set; }
    public DateOnly Date { get; set; }
    public short Slot { get; set; }
    public Guid? RecipeId { get; set; }
    public RecipeEntity? Recipe { get; set; }
    public Guid? FreezerBatchId { get; set; }
    public FreezerBatchEntity? FreezerBatch { get; set; }
    /// <summary>The <c>MealKind</c>: 1 recipe, 2 freezer, 3 leftovers, 4 takeaway, 5 a note.</summary>
    public short Kind { get; set; }
    public Guid? LeftoversOfEntryId { get; set; }
    public MealEntryEntity? LeftoversOf { get; set; }
    public Guid? TakeawayPlaceId { get; set; }
    public TakeawayPlaceEntity? TakeawayPlace { get; set; }
    public string Note { get; set; } = "";
    /// <summary>The meal's name when it was added; shown when the recipe or batch is gone.</summary>
    public string Title { get; set; } = "";
    /// <summary>Servings a parent typed, which win over who's eating; null means work them out.</summary>
    public int? ServingsOverride { get; set; }
    /// <summary>The picked lines of the recipe's pick groups, by name; null means the recipe's defaults.</summary>
    public string[]? Picks { get; set; }
    /// <summary>When the meal is served, local time on <see cref="Date"/>; null when nobody has said. Dishes take their meal's.</summary>
    public TimeOnly? ServeTime { get; set; }
    /// <summary>Cooked ahead (ADR-0019): the day, which is the day it really was once it's cooked, and when it starts. Both or neither. Its dishes have their meal's.</summary>
    public DateOnly? CookAheadOn { get; set; }
    public TimeOnly? CookAheadAt { get; set; }
    /// <summary>The day it's cooked, which how long it keeps counts from.</summary>
    public DateOnly CookedOn => CookAheadOn ?? Date;
    /// <summary>How heavy the meat is (grams, 100 to 15000) for a recipe that asks for a weight; null when nobody has said. A dish's is its own.</summary>
    public int? WeightGrams { get; set; }
    /// <summary>The <c>Doneness</c> wanted with <see cref="WeightGrams"/>; null or 0 means the guide's default.</summary>
    public short? Doneness { get; set; }
    /// <summary>For a planned freezer meal, the portions taken out of its batch; 0 otherwise.</summary>
    public int PortionsTaken { get; set; }
    public int ExtraToFreeze { get; set; }
    /// <summary>Cooked just for the freezer: nobody eats it, it buys for <see cref="ExtraToFreeze"/> only.</summary>
    public bool FreezerCook { get; set; }
    public bool Cooked { get; set; }
    /// <summary>The meal this dish is served with; null for a meal in its own right. Always the same day, slot and status.</summary>
    public Guid? WithEntryId { get; set; }
    public MealEntryEntity? With { get; set; }
    /// <summary>The <c>Course</c>; 0 when nobody has said.</summary>
    public short Course { get; set; }
    public short Status { get; set; }
    /// <summary>The first day of the week whose shopping list buys for this meal.</summary>
    public DateOnly ShoppingWeek { get; set; }
    /// <summary>The date it was on before its last move.</summary>
    public DateOnly? MovedFrom { get; set; }
    /// <summary>Why it was moved or skipped.</summary>
    public string Reason { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? CreatedByPersonId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>
    /// When it was put in its day and slot (added, chosen, or moved there): the slot's order. The first planned meal with
    /// nobody named takes everyone else home, so a meal that joins a slot goes to the end of it.
    /// </summary>
    public DateTimeOffset PlacedAt { get; set; }
    public List<MealVoteEntity> Votes { get; set; } = [];
    /// <summary>Who a parent said is eating; none means everyone home who isn't on another planned meal in the slot.</summary>
    public List<MealEntryEaterEntity> Eaters { get; set; } = [];
    /// <summary>Who's cooking it; dishes take their meal's.</summary>
    public List<MealEntryCookEntity> Cooks { get; set; } = [];
    /// <summary>What's been said of its early parts, when its recipe goes over days; the rest is worked out.</summary>
    public List<MealEntryPartEntity> Parts { get; set; } = [];
    /// <summary>For a pizza meal (its recipe is the dough), how big each pizza is, in millimetres; null for any other meal.</summary>
    public int? PizzaMm { get; set; }
    /// <summary>How many of its pizzas are for that night, when someone has said; null works it out from who's eating.</summary>
    public int? PizzasTonight { get; set; }
    /// <summary>A pizza meal's pizzas; for its leftovers, which of them they are (a blank name is any).</summary>
    public List<PizzaEntity> Pizzas { get; set; } = [];
    /// <summary>The saved meal with choices it was planned from (ADR-0017); null once that's gone, and <see cref="MealName"/> still says what it was.</summary>
    public Guid? SavedMealId { get; set; }
    public string MealName { get; set; } = "";
    /// <summary>What its several are called when they aren't pizzas ("burger"): <see cref="PizzaMm"/> is then 0. Empty for any other meal.</summary>
    public string Each { get; set; } = "";
    /// <summary>What's for everyone that isn't a recipe, for one person each (for one made, when it makes several).</summary>
    public List<MealLineEntity> Lines { get; set; } = [];
    /// <summary>A dish that's here because it was chosen to be made for the meal.</summary>
    public bool ForChoice { get; set; }
}

/// <summary>An ingredient line of a meal, and which part of it it's for (<c>MealLine</c>).</summary>
public abstract class LineOfMeal
{
    public int Position { get; set; }
    public decimal? Quantity { get; set; }
    public string Unit { get; set; } = "";
    public required string Name { get; set; }
    public string Note { get; set; } = "";
    public string OriginalText { get; set; } = "";
    public decimal? SecondQuantity { get; set; }
    public string SecondUnit { get; set; } = "";
    /// <summary>The <c>MealPartKind</c>; 0 is a topping.</summary>
    public short Part { get; set; }
    /// <summary>The household's own word for the part, or empty.</summary>
    public string Word { get; set; } = "";
    public bool AtTable { get; set; }
    /// <summary>The recipe it can be made from; null for a plain ingredient, or once the recipe is deleted.</summary>
    public Guid? RecipeId { get; set; }
    public RecipeEntity? Recipe { get; set; }
    public bool Make { get; set; }
}

/// <summary>One line for everyone, of a planned meal (<see cref="EntryId"/>) or of a cook as it was started (<see cref="SessionId"/>).</summary>
public sealed class MealLineEntity : LineOfMeal
{
    public Guid Id { get; set; }
    public Guid? EntryId { get; set; }
    public Guid? SessionId { get; set; }
    /// <summary>The freezer batch it comes from, when that was chosen.</summary>
    public Guid? FreezerBatchId { get; set; }
}

/// <summary>
/// A pizza and what goes on it: one kind on a planned meal (<see cref="EntryId"/>), the same as it was when a cook was started
/// (<see cref="SessionId"/>), or, with neither, one kept by name to use again.
/// </summary>
public sealed class PizzaEntity
{
    public Guid Id { get; set; }
    public Guid? EntryId { get; set; }
    public Guid? SessionId { get; set; }
    public short Position { get; set; }
    public required string Name { get; set; }
    /// <summary>The name trimmed, lower-cased and single-spaced: unique among those kept.</summary>
    public required string NameKey { get; set; }
    public int Count { get; set; } = 1;
    /// <summary>The size its toppings are written for, in millimetres; 0 on leftovers, which have none.</summary>
    public int WrittenMm { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>For one kept by name, the saved meal it's a kind of when that isn't pizza.</summary>
    public Guid? SavedMealId { get; set; }
    public List<PizzaToppingEntity> Toppings { get; set; } = [];
}

/// <summary>How one recipe of a meal's favourite is made, where that isn't as the recipe has it (<see cref="FavouriteMade"/>).</summary>
public sealed class PizzaMadeEntity
{
    public Guid PizzaId { get; set; }
    public Guid RecipeId { get; set; }
    /// <summary>What's picked from its groups; null for the recipe's defaults.</summary>
    public string[]? Picks { get; set; }
    /// <summary>The groups it had when that was said: one it has got since is as usual.</summary>
    public string[]? PickGroups { get; set; }
    public short? Doneness { get; set; }
}

/// <summary>One topping of a pizza, for one of them at the size it's written for.</summary>
public sealed class PizzaToppingEntity : LineOfMeal
{
    public Guid PizzaId { get; set; }
}

/// <summary>What somebody said to cooking two meals of one recipe at once (ADR-0013). A pair nobody has answered has no row.</summary>
public sealed class CookOnceEntity
{
    public const short Accepted = 1;
    public const short Declined = 2;

    public Guid LaterEntryId { get; set; }
    public Guid FirstEntryId { get; set; }
    public short State { get; set; }
    /// <summary>What the later meal had picked before it became leftovers, to put back; null for the recipe's defaults.</summary>
    public string[]? Picks { get; set; }
    public string SaidBy { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? SaidByPersonId { get; set; }
    public DateTimeOffset SaidAt { get; set; }
}

/// <summary>A meal kept to plan again: fixed dishes, or parts to choose from (ADR-0017).</summary>
public sealed class SavedMealEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    /// <summary>The name trimmed, lower-cased and single-spaced: unique.</summary>
    public required string NameKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>What's always in it; for one with <see cref="Parts"/>, the recipes among its usual choices, so what only knows dishes can still plan it.</summary>
    public List<SavedMealDishEntity> Dishes { get; set; } = [];
    /// <summary>None for a meal of fixed dishes: each is then a part with one thing in it.</summary>
    public List<SavedMealPartEntity> Parts { get; set; } = [];
    public string[] OtherNames { get; set; } = [];
    /// <summary>It makes several, each with its own.</summary>
    public bool Several { get; set; }
    public int SeveralCount { get; set; }
    public bool Sized { get; set; }
    public int SizeMm { get; set; }
    /// <summary>The size its choices are written for, so the home changing its usual size changes no amount.</summary>
    public int WrittenMm { get; set; }
    public string Each { get; set; } = "";
}

public sealed class SavedMealPartEntity
{
    public Guid Id { get; set; }
    public Guid SavedMealId { get; set; }
    public short Position { get; set; }
    /// <summary>The <c>MealPartKind</c>.</summary>
    public short Kind { get; set; }
    public string Word { get; set; } = "";
    public bool PickMany { get; set; }
    public int AtLeast { get; set; }
    public int AtMost { get; set; }
    public bool Required { get; set; }
    public bool AtTable { get; set; }
    public bool Shared { get; set; }
    public List<SavedMealChoiceEntity> Choices { get; set; } = [];
}

/// <summary>One thing a part can be, for one of them.</summary>
public sealed class SavedMealChoiceEntity : LineOfMeal
{
    public Guid PartId { get; set; }
    public bool Usual { get; set; }
    public bool CanBuy { get; set; }
}

public sealed class SavedMealDishEntity
{
    public Guid Id { get; set; }
    public Guid SavedMealId { get; set; }
    public short Position { get; set; }
    /// <summary>Null for something simple, or once the recipe is deleted: then <see cref="Title"/> says what it was.</summary>
    public Guid? RecipeId { get; set; }
    public RecipeEntity? Recipe { get; set; }
    public required string Title { get; set; }
    /// <summary>Course, or 0 to follow the recipe.</summary>
    public short Course { get; set; }
}

public sealed class TakeawayPlaceEntity
{
    public Guid Id { get; set; }
    /// <summary>The move it was left at, in <c>home.moves</c>, as it doesn't deliver to the new home (Foyer's ADR-0027). Null for one they use. It's hidden from everything that doesn't ask for it.</summary>
    public Guid? LeftWith { get; set; }
    public required string Name { get; set; }
    /// <summary>The name trimmed, lower-cased and single-spaced: unique.</summary>
    public required string NameKey { get; set; }
    public string MenuUrl { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class MealVoteEntity
{
    public Guid EntryId { get; set; }
    public required string VoterSubject { get; set; }
    public string VoterName { get; set; } = "";
    /// <summary>The person who cast the vote; null for a vote from before people, until its sign-in is claimed.</summary>
    public Guid? PersonId { get; set; }
    public PersonEntity? Person { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ShoppingCheckEntity
{
    public DateOnly WeekStart { get; set; }
    public required string ItemKey { get; set; }
    /// <summary>The household's explicit tick for the week; overrides what's on hand.</summary>
    public bool Checked { get; set; } = true;
    public DateTimeOffset CheckedAt { get; set; }
}

/// <summary>A week whose shopping is done: meals moved out of it stay on its list.</summary>
public sealed class ShoppedWeekEntity
{
    public DateOnly WeekStart { get; set; }
    /// <summary>The <c>ShoppedVia</c>: 1 done, 2 Coles.</summary>
    public short Via { get; set; }
    public string ShoppedBy { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? ShoppedByPersonId { get; set; }
    public DateTimeOffset ShoppedAt { get; set; }
}

/// <summary>Packs of a product sent to the Coles trolley for a week's list, so they aren't sent twice.</summary>
public sealed class ColesSendEntity
{
    public DateOnly WeekStart { get; set; }
    public string Stockcode { get; set; } = "";
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
    public string SentBy { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? SentByPersonId { get; set; }
    public DateTimeOffset SentAt { get; set; }
}

public sealed class FreezerBatchEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public Guid? RecipeId { get; set; }
    public int Portions { get; set; }
    /// <summary>Portions each container holds; 0 when not recorded.</summary>
    public int PortionsPerContainer { get; set; }
    /// <summary>Which part of the meal was frozen ("Just the ragu, no pasta"); empty for all of it.</summary>
    public string Part { get; set; } = "";
    /// <summary>The recipe that finishes the meal ("Cook spaghetti"), when the batch isn't all of it; null for none.</summary>
    public Guid? FinishRecipeId { get; set; }
    public RecipeEntity? FinishRecipe { get; set; }
    public DateOnly FrozenOn { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PantryItemEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Key { get; set; }
    public short Location { get; set; }
    public string Note { get; set; } = "";
    public bool InSeason { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class RoastProfileEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public int OvenC { get; set; }
    public int BenchMinutes { get; set; }
    public int InitialMinutes { get; set; }
    public string InitialNote { get; set; } = "";
    public int RestMinutes { get; set; }
    public string Notes { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public List<RoastTimingEntity> Timings { get; set; } = [];
}

public sealed class RoastTimingEntity
{
    public Guid ProfileId { get; set; }
    public short Doneness { get; set; }
    public decimal MinutesPerKg { get; set; }
    public int TargetCoreC { get; set; }
}

/// <summary>One change of the day weeks start on. The last is the one in force; before the first it's Saturday.</summary>
public sealed class WeekChangeEntity
{
    public int Number { get; set; }
    /// <summary>A <see cref="DayOfWeek"/>, as is <see cref="Was"/>.</summary>
    public short Starts { get; set; }
    public short Was { get; set; }
    /// <summary>It undid the change before it, so the lists are as they were before both.</summary>
    public bool PutBack { get; set; }
    public string ChangedBy { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? ChangedByPersonId { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>Which list a meal was on before the last change and which it was given, so that putting it back can.</summary>
public sealed class WeekChangeMealEntity
{
    public Guid EntryId { get; set; }
    public DateOnly Date { get; set; }
    public DateOnly Before { get; set; }
    public DateOnly Given { get; set; }
}

/// <summary>An early part of a planned meal whose recipe has a long wait: when someone moved it to, and when it was done. A part nobody has touched has no row.</summary>
public sealed class MealEntryPartEntity
{
    public Guid EntryId { get; set; }
    /// <summary>1-based, by the recipe's long waits.</summary>
    public short Number { get; set; }
    /// <summary>When someone said it starts; null leaves it to the plan.</summary>
    public DateTimeOffset? StartAt { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    public Guid? DoneBy { get; set; }
}
