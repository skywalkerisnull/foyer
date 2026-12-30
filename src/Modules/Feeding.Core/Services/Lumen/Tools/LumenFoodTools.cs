using System.Text.Json;

namespace Feeding.Services.Lumen.Tools;

/// <summary>
/// Food-catalog read tools (ADR-0009 Wave 2) — let Lumen ground meal ideas in what
/// foods/meals exist and what's been tried, not just what's been logged.
/// </summary>
public sealed class GetCatalogTool : LumenToolBase
{
    private readonly LumenFoodService _food;
    public GetCatalogTool(LumenFoodService food, ITimezoneSessionService tz) : base(tz) => _food = food;

    public override string Name => "get_catalog";
    public override string Description =>
        "The defined food catalog: meals (with their component foods) and foods/ingredients (with allergen "
        + "classifications and when each was last eaten). Use for meal ideas / 'what can I make / what does the baby like' "
        + "— suggest existing meals the baby hasn't had lately or recombine foods they've tolerated.";

    public override string ParametersSchemaJson => """{"type":"object","properties":{}}""";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct) => J(await _food.GetCatalogAsync());
}

public sealed class GetFoodIntroductionsTool : LumenToolBase
{
    private readonly LumenFoodService _food;
    public GetFoodIntroductionsTool(LumenFoodService food, ITimezoneSessionService tz) : base(tz) => _food = food;

    public override string Name => "get_food_introductions";
    public override string Description =>
        "What's been introduced: allergen-group coverage (which groups the baby has had vs NOT, and which are due again), "
        + "recent first-tries, foods not yet tried, and reactions to avoid. Use for 'what new foods should we try' / "
        + "'what allergens has the baby had' — the not-yet-introduced groups + untried foods are the things worth suggesting.";

    public override string ParametersSchemaJson => """{"type":"object","properties":{}}""";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct) => J(await _food.GetIntroductionsAsync());
}

public sealed class GetPlanTool : LumenToolBase
{
    private readonly FoodPlanService _plans;
    public GetPlanTool(FoodPlanService plans, ITimezoneSessionService tz) : base(tz) => _plans = plans;

    public override string Name => "get_plan";
    public override string Description =>
        "The CURRENT 14-day meal plan — each slot's date, meal and item (meal/food/ingredient). Call this before "
        + "editing a plan so you change only the slots the caregiver wants and leave the rest, and for 'what's planned'.";

    public override string ParametersSchemaJson => """{"type":"object","properties":{}}""";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(Tz.ConvertUtcToUserLocal(DateTime.UtcNow));
        var plan = await _plans.GetPlanAsync(today, 14);
        return J(new
        {
            from = today.ToString("dd/MM/yyyy"),
            days = 14,
            entries = plan.Select(p => new
            {
                date = p.PlanDate.ToString("yyyy-MM-dd"),
                meal = p.MealType.ToString(),
                item = p.DisplayName,
                type = p.MealId is not null ? "meal" : (p.Food?.Tier.ToString() ?? "food"),
            }),
        });
    }
}

public sealed class GetPlanAdherenceTool : LumenToolBase
{
    private readonly FoodPlanService _plans;
    public GetPlanAdherenceTool(FoodPlanService plans, ITimezoneSessionService tz) : base(tz) => _plans = plans;

    public override string Name => "get_plan_adherence";
    public override string Description =>
        "How well the 14-day meal plan was followed over a window: each planned slot with whether it was met that "
        + "day (a food slot by a matching food log, a meal slot by a matching meal log), plus an overall adherence %. "
        + "Use for 'how well have we stuck to the plan'. Defaults to the last 14 days.";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        var start = DateOnly.FromDateTime(Tz.ConvertUtcToUserLocal(f));
        var end = DateOnly.FromDateTime(Tz.ConvertUtcToUserLocal(t));
        var rows = await _plans.GetAdherenceAsync(start, end);
        var planned = rows.Count;
        var completed = rows.Count(r => r.IsCompleted);
        return J(new
        {
            window = new { from = start.ToString("dd/MM/yyyy"), to = end.ToString("dd/MM/yyyy") },
            plannedSlots = planned,
            completed,
            adherencePercent = planned > 0 ? (int)Math.Round(100.0 * completed / planned) : (int?)null,
            entries = rows.OrderBy(r => r.Plan.PlanDate).Select(r => new
            {
                date = r.Plan.PlanDate.ToString("dd/MM/yyyy"),
                meal = r.Plan.MealType.ToString(),
                item = r.Plan.DisplayName,
                completed = r.IsCompleted,
            }),
        });
    }
}
