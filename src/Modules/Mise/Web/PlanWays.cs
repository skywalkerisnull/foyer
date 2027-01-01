using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>How the plan goes for whoever is looking, as they or the home chose (<see cref="MiseSettings"/>): read once for a page, and handed to what works it out.</summary>
public sealed record PlanWays
{
    /// <summary>The day the home's weeks start on.</summary>
    public DayOfWeek WeekStarts { get; init; } = MiseSettings.WeekStarts.Usually();
    /// <summary>However the plan is shown, at most this many days before today are on it.</summary>
    public int DaysBack { get; init; } = MiseSettings.DaysBack.Usually();
    /// <summary>The days in a rolling week, past ones and today with them.</summary>
    public int DaysShown { get; init; } = MiseSettings.DaysShown.Usually();
    /// <summary>How many weeks after the opened day's "Which days?" goes.</summary>
    public int WeeksAhead { get; init; } = MiseSettings.WeeksAhead.Usually();
    public bool SnacksAlways { get; init; } = MiseSettings.SnacksAlways.Usually();
    public bool SupperAlways { get; init; } = MiseSettings.SupperAlways.Usually();
    /// <summary>What a meal is for when nobody has said.</summary>
    public MealSlot NewMeal { get; init; } = Slot(MiseSettings.NewMealSlot.Usually());
    /// <summary>The slots "Which days?" always has.</summary>
    public string WhichDays { get; init; } = MiseSettings.WhichDaysSlots.Usually();
    public int FreeNightReach { get; init; } = MiseSettings.FreeNightReach.Usually();
    public int LeftoversLatest { get; init; } = MiseSettings.LeftoversLatest.Usually();
    public int FridgeDays { get; init; } = MiseSettings.FridgeDays.Usually();
    /// <summary>How late leftovers can be eaten from the fridge.</summary>
    public int Keeps => Math.Min(FridgeDays, LeftoversLatest);
    public int FreezerPortions { get; init; } = MiseSettings.FreezerOnlyPortions.Usually();
    /// <summary>What a meal serves while the household has nobody in it.</summary>
    public int Serves { get; init; } = MiseSettings.ServesWhenUnknown.Usually();
    /// <summary>Whether a search puts meals above recipes, or among them.</summary>
    public bool MealsFirst { get; init; } = MiseSettings.MealsFirst.Usually() == "first";
    public int ShelfResults { get; init; } = MiseSettings.ShelfResults.Usually();
    public int ShelfGarden { get; init; } = MiseSettings.ShelfGarden.Usually();

    public static PlanWays Usual { get; } = new();

    public static PlanWays For(HttpContext http)
    {
        var settings = http.RequestServices.GetRequiredService<ISettings>();
        T Get<T>(Setting<T> setting) => settings.Get(setting, http);
        return new()
        {
            WeekStarts = http.RequestServices.GetRequiredService<WeekRule>().Starts,
            DaysBack = Get(MiseSettings.DaysBack), DaysShown = Get(MiseSettings.DaysShown), WeeksAhead = Get(MiseSettings.WeeksAhead),
            SnacksAlways = Get(MiseSettings.SnacksAlways), SupperAlways = Get(MiseSettings.SupperAlways),
            NewMeal = Slot(Get(MiseSettings.NewMealSlot)), WhichDays = Get(MiseSettings.WhichDaysSlots), FreeNightReach = Get(MiseSettings.FreeNightReach),
            LeftoversLatest = Get(MiseSettings.LeftoversLatest), FridgeDays = Get(MiseSettings.FridgeDays), FreezerPortions = Get(MiseSettings.FreezerOnlyPortions), Serves = Get(MiseSettings.ServesWhenUnknown),
            MealsFirst = Get(MiseSettings.MealsFirst) == "first", ShelfResults = Get(MiseSettings.ShelfResults), ShelfGarden = Get(MiseSettings.ShelfGarden),
        };
    }

    public bool Always(MealSlot slot) => slot switch { MealSlot.Snacks => SnacksAlways, MealSlot.Supper => SupperAlways, _ => true };

    public bool AsksWhichDays(MealSlot slot) => WhichDays.Split(',').Any(s => Slot(s) == slot);

    /// <summary>What a meal is for when whoever is asking hasn't said.</summary>
    public static MealSlot NewMealOf(ISettings settings, HttpContext? http) => Slot(settings.Get(MiseSettings.NewMealSlot, http));

    private static MealSlot Slot(string name) => PlanView.Slots.First(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Slot;
}
