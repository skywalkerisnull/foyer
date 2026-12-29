using System.Globalization;
using Feeding.Contracts.V1;
using Foyer;

namespace Feeding.Module.Web;

/// <param name="TakenOff">Something it took off, by which all of that can be brought back.</param>
public sealed record SittingSaved(bool Saved, Posted Fields, IReadOnlyDictionary<string, string> Errors, Clash? Clash = null, string? TakenOff = null);

/// <summary>Changing everything eaten together, as Corrections does one record.</summary>
public sealed class Sittings(FeedingClient api, Household home)
{
    public const string Kind = "sitting";

    public static string Address(string serving) => $"/feeding/solids/sitting/{serving}";
    /// <summary>The page it was opened from: the solids page, unless its address says another.</summary>
    public static TimelineAt From(Microsoft.AspNetCore.Http.IQueryCollection query, Ways ways) => query.ContainsKey("view") || query.ContainsKey("back") ? TimelineAt.Of(query, ways) : TimelineAt.FromPage("solids", TimelineAt.Of(query, ways).Baby);
    /// <summary>What was done, for the address gone back to.</summary>
    public static string Done(SittingSaved saved) => saved.TakenOff is { } gone ? $"less-{gone}" : "saved";
    public static IReadOnlyList<int> Foods(Sitting s) => [.. s.Servings.Where(o => !o.HasMealId).SelectMany(o => o.Foods).Select(f => f.FoodId).Distinct()];
    public static IReadOnlyList<int> Meals(Sitting s) => [.. s.Servings.Where(o => o.HasMealId).Select(o => o.MealId).Distinct()];
    /// <summary>"Lunch", or what to call one nobody said the meal of.</summary>
    public static string Meal(MealOfDay meal) => meal == MealOfDay.Unspecified ? "Solids" : meal.ToString();

    /// <summary>What a food or a meal was eaten with, if anything: tapping any one of it opens it all.</summary>
    public async Task<Sitting?> TogetherAsync(string kind, int id, CancellationToken ct) =>
        kind is "solids" or "meal" && await api.SittingAsync($"{(kind == "meal" ? "meal" : "food")}-{id}", ct) is { Servings.Count: > 1 } all ? all : null;

    public Posted Of(Sitting s) => new Posted(new Dictionary<string, string>
    {
        ["seen"] = s.Version, ["date"] = s.Date, ["time"] = home.Time(s.Time), ["meal_of_day"] = ((int)s.MealOfDay).ToString(CultureInfo.InvariantCulture), ["notes"] = s.Notes,
        ["food_ids"] = Posted.Text(Foods(s)), ["meal_ids"] = Posted.Text(Meals(s)),
    }).Opened();

    public async Task<SittingSaved> SaveAsync(string id, Posted p, CancellationToken ct)
    {
        try
        {
            var (now, errors) = (await api.SittingAsync(id, ct), new Dictionary<string, string>());
            var mine = Asked(now, p, errors);
            if (errors.Count > 0) return new(false, p, errors);
            try
            {
                var after = await api.ChangeAsync(mine, ct);
                return new(true, p, Logbook.NoErrors, TakenOff: now.Servings.FirstOrDefault(s => after.Servings.All(a => a.Id != s.Id))?.Id);
            }
            catch (ApiChangedException)
            {
                now = await api.SittingAsync(id, ct);
                var opened = Asked(now, p.Before(), []);
                p = p.Onto(Of(now));
                mine = Asked(now, p, errors);
                // Already as typed: Save was pressed twice, and the first did it.
                if (errors.Count == 0 && Same(now, mine)) return new(true, p, Logbook.NoErrors);
                var foods = (await api.FoodsAsync(home.Zone.Id, ct, deleted: true)).ToDictionary(f => f.Id, f => f.Name);
                var meals = (await api.MealsAsync(ct, deleted: true)).ToDictionary(m => m.Id, m => m.Name);
                var asIs = Asked(now, Of(now), []);
                return new(false, p, errors, new([.. Lines(asIs).Zip(Lines(mine), Lines(opened)).Where(l => l.First != l.Second || l.First != l.Third).Select(l => (l.First.Name, l.First.Is, l.Second.Is))]));

                IEnumerable<(string Name, string Is)> Lines(UpdateSittingRequest s) =>
                [
                    ("Eaten", Named(s)), ("Meal", s.MealOfDay == MealOfDay.Unspecified ? "Not said" : s.MealOfDay.ToString()), ("When", s.Time is null ? "" : home.When(s.Time)),
                    ("Notes", !s.HasNotes ? "Each has its own" : s.Notes.Length > 0 ? s.Notes : "None"),
                ];
                string Named(UpdateSittingRequest s) => string.Join(", ", s.MealIds.Select(m => meals.GetValueOrDefault(m, "One that's gone")).Concat(s.FoodIds.Select(f => foods.GetValueOrDefault(f, "One that's gone"))).Concat(s.NewFoods.Select(f => f.Name)).Order(StringComparer.CurrentCultureIgnoreCase));
            }
        }
        catch (ApiNotFoundException)
        {
            return new(false, p, new Dictionary<string, string> { [""] = "This was deleted while you had it open. It can be restored from the timeline." });
        }
        catch (ApiValidationException e)
        {
            return new(false, p, e.Fields.Count > 0 ? e.Fields.ToDictionary(f => f.Key == "new_foods" ? "new_food" : f.Key, f => f.Value) : new Dictionary<string, string> { [""] = e.Message });
        }
    }

    private UpdateSittingRequest Asked(Sitting now, Posted p, Dictionary<string, string> errors)
    {
        var asked = new UpdateSittingRequest
        {
            Id = now.Id, Version = p["seen"], Time = home.Instant(p, now.Date, now.Time, errors), TimeZone = home.Zone.Id, MealOfDay = (MealOfDay)p.Choice("meal_of_day"),
            FoodIds = { p.Ids("food_ids") }, MealIds = { p.Ids("meal_ids") },
        };
        // Where each has notes of its own, an empty box says nothing about them.
        if (now.HasNotes || p["notes"].Trim().Length > 0) asked.Notes = p["notes"].Trim();
        asked.NewFoods.Add(p.NewFoods());
        return asked;
    }

    private static bool Same(Sitting now, UpdateSittingRequest mine) =>
        Equals(now.Time, mine.Time) && now.MealOfDay == mine.MealOfDay && (!mine.HasNotes || (now.HasNotes && now.Notes == mine.Notes)) && Foods(now).ToHashSet().SetEquals(mine.FoodIds) && Meals(now).ToHashSet().SetEquals(mine.MealIds)
        && mine.NewFoods.All(f => now.Servings.Any(s => !s.HasMealId && string.Equals(s.Name, f.Name, StringComparison.OrdinalIgnoreCase)));
}
