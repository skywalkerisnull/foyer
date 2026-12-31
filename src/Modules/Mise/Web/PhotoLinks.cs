using System.Text.RegularExpressions;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Web;

/// <summary>Where a recipe's photos are, what they're called, and where someone goes back to from one (ADR-0015).</summary>
public static partial class PhotoLinks
{
    public static string Small(RecipePhoto photo) => $"/mise/recipe-photos/{photo.Id}/small";
    public static string Large(RecipePhoto photo) => $"/mise/recipe-photos/{photo.Id}/large";

    /// <summary>The photo by itself, large. Without a <paramref name="back"/> it's opened from its recipe, where it can be changed too.</summary>
    public static string Open(string recipeId, RecipePhoto photo, string? back = null, bool fragment = false) =>
        $"/mise/recipes/{Uri.EscapeDataString(recipeId)}/photos/{(fragment ? "_photo/" : "")}{photo.Id}{Query(("back", back))}";

    /// <summary>Taking or choosing one: of the dish, or of a step (from 1).</summary>
    public static string Add(string recipeId, int step = 0, string? back = null, bool fragment = false) =>
        $"/mise/recipes/{Uri.EscapeDataString(recipeId)}/photos/{(fragment ? "_add" : "add")}{Query(("step", step == 0 ? null : step.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("back", back))}";

    public static string Alt(RecipePhoto photo, string title) => photo.Caption.Length > 0 ? photo.Caption : photo.StepNumber > 0 ? $"How step {photo.StepNumber} should look" : title;

    /// <summary>What it's of: "Step 3", or the dish by name.</summary>
    public static string Heading(RecipePhoto photo, string title) => photo.StepNumber > 0 ? $"Step {photo.StepNumber}" : title;

    /// <summary>The address to go back to: cook mode or the Cook tab when that's where they were, else the recipe. Never anywhere else, whatever's asked for.</summary>
    public static string Back(string recipeId, string? asked) => asked is not null && Cooking().IsMatch(asked) ? asked : $"/mise/recipes/{Uri.EscapeDataString(recipeId)}";

    /// <summary>The cook <paramref name="back"/> is in, when that's cook mode.</summary>
    public static string? CookOf(string back) => back.StartsWith(Sessions, StringComparison.Ordinal) ? back[Sessions.Length..].Split('/', '?')[0] : null;

    private const string Sessions = "/mise/cook/sessions/";

    [GeneratedRegex(@"^/mise/cook(/sessions/[0-9a-fA-F-]{36}(/(steps|ingredients|finish))?(\?step=\d{1,4})?|\?finished=[0-9a-fA-F-]{36})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Cooking();

    private static string Query(params (string Name, string? Value)[] with) =>
        string.Join('&', with.Where(w => !string.IsNullOrEmpty(w.Value)).Select(w => $"{w.Name}={Uri.EscapeDataString(w.Value!)}")) is { Length: > 0 } query ? "?" + query : "";
}
