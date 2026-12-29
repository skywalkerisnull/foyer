using System.Globalization;
using System.Text;
using Feeding.Models.Solids;

namespace Feeding.Services;

/// <summary>A food's name however it's typed, as the module's foods.js finds one: "natural  Yogurt" is "Natural yoghurt".</summary>
public static class FoodNames
{
    public static string Key(string name) => string.Join(' ', Plain(name).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The food there is of this name: spelt just so, or else another way.</summary>
    public static SolidFood? Find(string name, IEnumerable<SolidFood> foods)
    {
        var there = foods.Where(f => !f.IsDeleted).OrderBy(f => f.Id).ToList();
        return there.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) ?? there.FirstOrDefault(f => Key(f.Name) == Key(name));
    }

    /// <summary>With no accents or capitals, and one spelling of yoghurt.</summary>
    internal static string Plain(string text)
    {
        var plain = string.Concat(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
        return plain.Replace("yogh", "yog", StringComparison.Ordinal).Replace("yogou", "yogu", StringComparison.Ordinal);
    }
}
