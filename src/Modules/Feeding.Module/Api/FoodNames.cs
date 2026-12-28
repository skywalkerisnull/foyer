using System.Globalization;
using System.Text;

namespace Feeding.Module.Api;

/// <summary>A food's name however it's typed, as assets/foods.js finds one: "natural  Yogurt" is "Natural yoghurt".</summary>
internal static class FoodNames
{
    public static string Key(string name)
    {
        var plain = string.Concat(name.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
        return string.Join(' ', plain.Replace("yogh", "yog", StringComparison.Ordinal).Replace("yogou", "yogu", StringComparison.Ordinal).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
