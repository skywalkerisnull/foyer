using System.Globalization;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Household.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Web;

/// <summary>Words for a recipe's notes and the changes that come of them. Pure.</summary>
public static class NextTime
{
    public const string Ask = "Anything to change next time?";

    public const string NoRoomSentLater = "The recipe has as many notes as it can, so yours isn't kept with it yet.";

    /// <summary>What to do about a recipe with its most notes: <paramref name="may"/> when there's one this person can clear.</summary>
    public static string NoRoom(int most, string? dish, bool may, string to) =>
        $"{(dish is null ? "This recipe" : $"“{dish}”")} has {(most == 1 ? "1 note" : $"{most} notes")} already. {(may ? "Clear one" : "Ask an adult to clear one")} to {to}.";

    public static string RecipeUrl(string recipeId) => $"/mise/recipes/{Uri.EscapeDataString(recipeId)}";
    public static string ChangesUrl(string id) => $"/mise/recipe-changes/{Uri.EscapeDataString(id)}";

    /// <summary>The recipes of a cook, its own first: what a note can be about.</summary>
    public static IReadOnlyList<(string Id, string Title)> RecipesOf(CookSession session) =>
        [(session.RecipeId, session.Plan.Steps.FirstOrDefault(s => s.RecipeId == session.RecipeId && s.Dish.Length > 0)?.Dish ?? session.Title), .. session.Plan.Steps.Where(s => s.RecipeId.Length > 0 && s.RecipeId != session.RecipeId).Select(s => (s.RecipeId, s.Dish)).DistinctBy(s => s.RecipeId)];

    public static string Who(string personId, IReadOnlyList<Person> people) => people.FirstOrDefault(p => p.Id == personId)?.Name ?? "Someone";

    /// <summary>"today", "on Wednesday", "on 3 September", and the year when it's another.</summary>
    public static string When(Google.Protobuf.WellKnownTypes.Timestamp at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var (day, today) = (Day(at.ToDateTimeOffset(), zone), Day(now, zone));
        return (today.DayNumber - day.DayNumber) switch { <= 0 => "today", 1 => "yesterday", < 7 => "on " + MealText.DayName(day), _ => "on " + day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.GetCultureInfo("en-AU")) };
    }

    private static DateOnly Day(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    public static string Sentence(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];

    /// <summary>Who it goes to, inside a sentence: "a model on your own computer", and a name as it is.</summary>
    public static string To(string sentTo) => sentTo.StartsWith("A ", StringComparison.Ordinal) || sentTo.StartsWith("An ", StringComparison.Ordinal) || sentTo.StartsWith("The ", StringComparison.Ordinal) ? char.ToLowerInvariant(sentTo[0]) + sentTo[1..] : sentTo;

    public static string Things(int n) => n == 1 ? "1 thing" : $"{n} things";

    /// <summary>What a change is to.</summary>
    public static string Title(RecipeChange c) => c.Kind switch
    {
        RecipeChangeKind.Step => c.Before == c.After ? $"Step {c.Line}: its time" : $"Step {c.Line}",
        RecipeChangeKind.Picks => $"{c.PickGroup}: the usual",
        _ when c.Before.Length == 0 => "A new ingredient",
        _ when c.After.Length == 0 => "An ingredient to take out",
        _ => "An ingredient",
    };

    /// <summary>A line as it was and as it would be, each cut where it starts and stops being different. Empty for one that isn't there.</summary>
    public static (Part Before, Part After) Show(RecipeChange c)
    {
        var (before, after) = c.Kind switch
        {
            RecipeChangeKind.Step => (StepText.Plain(c.Before), StepText.Plain(c.After)),
            RecipeChangeKind.Picks => (CookText.Names([.. c.Before.Split('\n', StringSplitOptions.RemoveEmptyEntries)]), CookText.Names([.. c.After.Split('\n', StringSplitOptions.RemoveEmptyEntries)])),
            _ => (c.Before, c.After),
        };
        var (a, b) = (before.Split(' '), after.Split(' '));
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        var end = 0;
        while (end < a.Length - start && end < b.Length - start && a[^(end + 1)] == b[^(end + 1)]) end++;
        return (Cut(a), Cut(b));

        Part Cut(string[] words) => new(string.Join(' ', words[..start]), string.Join(' ', words[start..^end]), string.Join(' ', words[^end..]));
    }

    public readonly record struct Part(string Start, string Different, string End)
    {
        public bool Empty => Start.Length + Different.Length + End.Length == 0;
    }
}
