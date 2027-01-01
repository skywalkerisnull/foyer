namespace Mise.Server.Data;

/// <summary>
/// A shared cook of one recipe. It stores only what the plan is worked out from, plus what the cooks have done;
/// the plan itself is worked out afresh on every read (no snapshot).
/// </summary>
public sealed class CookSessionEntity
{
    public const short Active = 1;
    public const short Finished = 2;

    public Guid Id { get; set; }
    public Guid RecipeId { get; set; }
    /// <summary>The planned meal being cooked; null when started from the recipe, or once the meal is deleted.</summary>
    public Guid? MealEntryId { get; set; }
    /// <summary>The recipe's picks, fixed when the session starts; null means the recipe's defaults.</summary>
    public string[]? Picks { get; set; }
    public int Servings { get; set; }
    public int ExtraToFreeze { get; set; }
    /// <summary>For the meal's leftovers on later days, as planned when it started.</summary>
    public int LaterServings { get; set; }
    public int WeightGrams { get; set; }
    /// <summary>The <c>Doneness</c>, settled when it started; 0 where there's no guide.</summary>
    public short Doneness { get; set; }
    /// <summary>Work back from this. At most one of <see cref="ServeTime"/> and <see cref="StartTime"/>.</summary>
    public DateTimeOffset? ServeTime { get; set; }
    /// <summary>Work forward from this; "start now" stores the moment of Start, so every read gives the same clock.</summary>
    public DateTimeOffset? StartTime { get; set; }
    /// <summary>1 active, 2 finished.</summary>
    public short State { get; set; }
    /// <summary>Over days (a recipe with a long wait): the part of the plan it was started at; those before it were over. 1 otherwise.</summary>
    public short StartPart { get; set; } = 1;
    /// <summary>When <see cref="StartPart"/> was started, when that's an early part: <see cref="ServeTime"/> is still when it's eaten.</summary>
    public DateTimeOffset? PartStartedAt { get; set; }
    /// <summary>Minutes the oven took to heat in this home when it started, so changing that moves no cook under way; null for the usual, as before it was kept.</summary>
    public int? OvenHeats { get; set; }
    /// <summary>The air fryer's, the same.</summary>
    public int? AirFryerHeats { get; set; }
    /// <summary>Goes up by one with every change; bumping it takes the row lock that serialises cooks.</summary>
    public long Version { get; set; } = 1;
    public Guid? StartedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public bool MarkedCooked { get; set; }
    public Guid? FrozenBatchId { get; set; }
    public string Note { get; set; } = "";
    /// <summary>The recipe the note is still to be kept with, which had no room for it.</summary>
    public Guid? NoteWaitsFor { get; set; }
    public List<CookSessionCookEntity> Cooks { get; set; } = [];
    /// <summary>The other recipes of the meal cooked with it, fixed when it starts: steps and ingredients are numbered across them all.</summary>
    public List<CookSessionDishEntity> Dishes { get; set; } = [];
    public List<CookSessionStepEntity> Steps { get; set; } = [];
    public List<CookSessionTickEntity> Ticks { get; set; } = [];
    public List<CookSessionTimerEntity> Timers { get; set; } = [];
    /// <summary>For a pizza meal, how big each pizza is, in millimetres; null for any other cook.</summary>
    public int? PizzaMm { get; set; }
    /// <summary>Its pizzas, as the meal had them when it started or was last changed.</summary>
    public List<PizzaEntity> Pizzas { get; set; } = [];
    /// <summary>For a meal planned with choices (ADR-0017): what it's called, what its several are when they aren't pizzas, and what's for everyone. All as it started, or was last changed.</summary>
    public string MealName { get; set; } = "";
    /// <summary>What its recipe is cooked for when the meal is only a name, and that recipe is one of its dishes; null for the meal's own recipe, cooked for <see cref="Servings"/>.</summary>
    public int? RecipeServings { get; set; }
    /// <summary>How many what's for everyone is for: not what's frozen, nor the rest of a batch. 0 when there's nothing of that.</summary>
    public short LinesFor { get; set; }

    /// <summary>What's frozen of it is called: pizza, or what the recipe made.</summary>
    public string FrozenAs(string recipe) => PizzaMm is null ? recipe : TitleOr(recipe);

    /// <summary>What the cook is called: the meal's name, or for a recipe by itself its title.</summary>
    public string TitleOr(string recipe) => MealName.Length > 0 ? MealName : PizzaMm is null ? recipe : Plans.PizzaRules.Title;
    public string Each { get; set; } = "";
    public List<MealLineEntity> Lines { get; set; } = [];
}

public sealed class CookSessionDishEntity
{
    public Guid SessionId { get; set; }
    public short Position { get; set; }
    public Guid RecipeId { get; set; }
    public int Servings { get; set; }
    /// <summary>The dish's picks, fixed when the session starts; null means its recipe's defaults.</summary>
    public string[]? Picks { get; set; }
    /// <summary>A roast dish's weight (grams), fixed from its planned meal when the session starts; 0 for a dish that needs none.</summary>
    public int WeightGrams { get; set; }
    /// <summary>A roast dish's <c>Doneness</c>, fixed with <see cref="WeightGrams"/>; 0 for none.</summary>
    public short Doneness { get; set; }
}

public sealed class CookSessionCookEntity
{
    public Guid SessionId { get; set; }
    public Guid PersonId { get; set; }
    public DateTimeOffset JoinedAt { get; set; }
}

/// <summary>A step's claim and completion, keyed by its 1-based number.</summary>
public sealed class CookSessionStepEntity
{
    public Guid SessionId { get; set; }
    public short Number { get; set; }
    public Guid? ClaimedBy { get; set; }
    public Guid? DoneBy { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
}

/// <summary>A ticked ingredient, keyed by its 0-based index into the plan's ingredients.</summary>
public sealed class CookSessionTickEntity
{
    public Guid SessionId { get; set; }
    public short IngredientIndex { get; set; }
    public Guid? PersonId { get; set; }
    public DateTimeOffset TickedAt { get; set; }
}

/// <summary>A shared timer: a step's (one per step) or a free one with a label. DONE is derived, never stored.</summary>
public sealed class CookSessionTimerEntity
{
    public const short Running = 1;
    public const short Paused = 2;
    public const short Stopped = 4;

    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    /// <summary>The step it times; null for a free timer.</summary>
    public short? StepNumber { get; set; }
    public string Label { get; set; } = "";
    public int DurationSeconds { get; set; }
    /// <summary>How much of <see cref="DurationSeconds"/> was added since it was last started from its full length.</summary>
    public int AddedSeconds { get; set; }
    /// <summary>1 running, 2 paused, 4 stopped.</summary>
    public short State { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public int RemainingSeconds { get; set; }
    public Guid? StartedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
