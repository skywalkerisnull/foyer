using Microsoft.AspNetCore.WebUtilities;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;

namespace Mise.Server.Web;

/// <summary>Going from the start sheet to what's in the meal and back, with what was typed on the sheet kept. Pure.</summary>
public static class StartSheetLink
{
    // What's picked may have been changed there, so the plan says it again.
    private static readonly HashSet<string> Picks = new(StringComparer.Ordinal) { "pick", "picks_posted", "dpick", "dpicks_posted" };

    /// <summary>The page that changes what's in a planned meal, coming back to <paramref name="sheet"/>.</summary>
    public static string To(MealEntry entry, string sheet) => $"{MealChoiceText.EditUrl(entry)}?back={Uri.EscapeDataString(sheet)}";

    /// <summary><paramref name="back"/> when it's the address of a planned meal's start sheet, else null: it came from an address, so it could be anything.</summary>
    public static string? Valid(string? back) => Read(back) is null ? null : back;

    /// <summary>The sheet again for <paramref name="meal"/> as it is now; a fresh one when its main is another recipe. Null when there's none to go to.</summary>
    public static string? Return(string? back, MealEntry meal)
    {
        if (Read(back) is not var (recipe, query) || meal.RecipeId.Length == 0) return null;
        var same = string.Equals(recipe, meal.RecipeId, StringComparison.OrdinalIgnoreCase);
        var kept = query.Where(f => same ? !Picks.Contains(f.Key) && (f.Key != "doneness" || meal.Doneness == Doneness.Unspecified) : f.Key is "entry" or "week");
        return $"/mise/recipes/{Uri.EscapeDataString(meal.RecipeId)}/prep?{string.Join('&', kept.Select(f => $"{f.Key}={Uri.EscapeDataString(f.Value)}"))}";
    }

    private static (string Recipe, List<KeyValuePair<string, string>> Query)? Read(string? back)
    {
        if (back?.Split('?', 2) is not [var path, var query] || path.Split('/') is not ["", "mise", "recipes", var recipe, "prep"] || !Guid.TryParse(recipe, out _)) return null;
        List<KeyValuePair<string, string>> fields = [.. QueryHelpers.ParseQuery(query).SelectMany(f => f.Value.Select(v => new KeyValuePair<string, string>(f.Key, v ?? "")))];
        return fields.Exists(f => f.Key == "entry") && fields.TrueForAll(f => f.Key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) ? (recipe, fields) : null;
    }
}
