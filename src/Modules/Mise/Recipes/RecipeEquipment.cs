using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;

namespace Mise.Server.Recipes;

/// <summary>
/// What a recipe is mainly made with, when nobody has said: a gravy boat for a sauce, else the most telling thing its steps use. A gelato's custard
/// is made in a saucepan, but it's the ice cream maker that says what it is.
/// </summary>
public static partial class RecipeEquipment
{
    public static Equipment Shown(RecipeEntity e) => Shown(e.Equipment, e.EquipmentFound);

    public static Equipment Shown(short said, short? found) => (Equipment)(said != 0 ? said : found ?? 0);

    public static Equipment Find(RecipeEntity e)
    {
        if ((Course)e.Course == Course.Sauce || (e.Course == 0 && e.Tags.Contains("sauce"))) return Equipment.GravyBoat;
        var steps = string.Join('\n', e.Steps.OrderBy(s => s.Position).Select(s => s.Text));
        foreach (var (pattern, equipment) in Telling)
        {
            if (pattern.IsMatch(steps)) return equipment;
        }

        if (e.Steps.Any(s => s.Appliance == (short)Appliance.AirFryer)) return Equipment.AirFryer;
        if (e.RoastProfileId is not null || e.Steps.Any(s => s.Appliance == (short)Appliance.Oven)) return Equipment.Oven;
        foreach (var (pattern, equipment) in Everyday)
        {
            if (pattern.IsMatch(steps)) return equipment;
        }

        return Equipment.Unspecified;
    }

    /// <summary>Works out those saved before this was: once each, at start-up.</summary>
    public static async Task FillAsync(MiseDbContext db, CancellationToken ct)
    {
        foreach (var recipe in await db.Recipes.Include(r => r.Steps).Where(r => r.EquipmentFound == null).ToListAsync(ct)) recipe.EquipmentFound = (short)Find(recipe);
        await db.SaveChangesAsync(ct);
    }

    // Used for one kind of cooking and nothing else, so it wins over the pots and ovens beside it.
    private static readonly (Regex, Equipment)[] Telling =
    [
        (IceCream(), Equipment.IceCreamMaker), (Smoker(), Equipment.Smoker), (Pizza(), Equipment.PizzaOven), (Barbecue(), Equipment.Barbecue),
        (Slow(), Equipment.SlowCooker), (Pressure(), Equipment.PressureCooker), (Rice(), Equipment.RiceCooker), (AirFryer(), Equipment.AirFryer),
    ];

    private static readonly (Regex, Equipment)[] Everyday =
    [
        (Oven(), Equipment.Oven), (Pan(), Equipment.FryingPan), (Pot(), Equipment.Pot), (Blender(), Equipment.Blender), (Mixer(), Equipment.Mixer),
        (Microwave(), Equipment.Microwave),
    ];

    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"\bcreami\b|\bninja (?:container|tub|pint)s?\b|\bice[- ]?cream (?:maker|machine|churn)|\bchurn", Any)]
    private static partial Regex IceCream();

    [GeneratedRegex(@"\bsmoker\b|\bsmoke (?:it |them |the \w+ )?(?:at|for|until)\b", Any)]
    private static partial Regex Smoker();

    [GeneratedRegex(@"\bpizza oven\b", Any)]
    private static partial Regex Pizza();

    // "BBQ sauce" and "BBQ pork" are ingredients.
    [GeneratedRegex(@"\b(?:on|heat|preheat|light|hot) (?:the |a |your )?(?:hot )?(?:barbecue|bbq|barbeque)\b(?! (?:sauce|pork))|\bbarbecue (?:for|until|over)\b|\bchar-?grill", Any)]
    private static partial Regex Barbecue();

    [GeneratedRegex(@"\bslow[- ]cook", Any)]
    private static partial Regex Slow();

    [GeneratedRegex(@"\bpressure[- ]cook|\binstant pot\b", Any)]
    private static partial Regex Pressure();

    [GeneratedRegex(@"\brice cooker\b", Any)]
    private static partial Regex Rice();

    [GeneratedRegex(@"\bair[- ]?fry", Any)]
    private static partial Regex AirFryer();

    // Not "before baking", which may be days off, nor "baking powder".
    [GeneratedRegex(@"(?<!\b(?:low|warm) )\boven\b|\bbake\b", Any)]
    private static partial Regex Oven();

    [GeneratedRegex(@"\b(?:frying[- ]?pan|frypan|skillet|wok|pan[- ]?fry|stir[- ]?fry|fry|saut[ée])\b|\b(?:stainless[- ]steel|non[- ]?stick|cast[- ]iron|heavy[- ]based) pan\b|\bpan (?:on|over) (?:a |the )?(?:low|medium|high|heat)", Any)]
    private static partial Regex Pan();

    [GeneratedRegex(@"\b(?:saucepan|stockpot|pot|simmer|boil)\b", Any)]
    private static partial Regex Pot();

    [GeneratedRegex(@"\b(?:blender|food processor|blitz|blend|whizz)\b", Any)]
    private static partial Regex Blender();

    [GeneratedRegex(@"\b(?:mixer|dough hook|electric beaters?)\b", Any)]
    private static partial Regex Mixer();

    [GeneratedRegex(@"\bmicrowave\b", Any)]
    private static partial Regex Microwave();
}
