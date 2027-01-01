using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Mise.Contracts.Household.V1;
using Mise.Server.Auth;
using Mise.Server.Coles;
using Mise.Server.Household;

namespace Mise.Server.Web;

/// <summary>What Mise would like settled while Foyer is being set up (Foyer's ADR-0026), and its own page for it, /mise/setup.</summary>
internal sealed class KitchenSetup(MiseApiClient api, IPeople home, ISettings settings, IOptionsSnapshot<ColesOptions> coles) : ISetup
{
    public const string Page = "/mise/setup";
    public const string Eating = "mise.people", Allergies = "mise.allergies", Dinner = "mise.dinner", Shop = "mise.shop", Starters = "mise.starters", Meals = "mise.meals";

    public string Module => MiseModule.Id;

    public async Task<IReadOnlyList<SetupStep>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var (asked, recipes, meals) = (api.ListPeopleAsync(ct), api.ListRecipesAsync(null, ct), api.ListSavedMealsAsync(ct));
        var people = await asked;
        return Steps(people, NotHere(await home.AllAsync(ct), people), (await recipes).Recipes.Count, (await meals).Count, settings, coles.Value.CanSearch);
    }

    /// <summary>The steps, from what's there. Pure.</summary>
    public static IReadOnlyList<SetupStep> Steps(IReadOnlyList<Person> people, IReadOnlyList<HomePerson> missing, int recipes, int meals, ISettings settings, bool canSearch)
    {
        var unsaid = people.Where(p => !p.AllergiesSaid).Select(p => p.Name).ToList();
        return
        [
            new(Eating, "Who eats with you?", missing.Count == 0 ? "Everyone’s in Mise" : $"{Listed(missing.Select(p => p.Name))} {(missing.Count == 1 ? "isn’t" : "aren’t")} in Mise yet", Page, missing.Count == 0, BySaying: true),
            new(Allergies, "Any allergies?", "Used to warn you on recipes and the plan", Page, unsaid.Count == 0,
                unsaid.Count == 0 ? null : $"Nobody has said if {Listed(unsaid, "or")} has an allergy"),
            new(Dinner, "When’s dinner, usually?", "Used to work out when to start cooking", Page, BySaying: true),
            new(Shop, "Where do you shop?", settings.Get(MiseSettings.Coles) ? "Coles" : "Used to find products and fill your trolley", Page, BySaying: true,
                // Products were being looked up in a store nobody here had chosen, or can't be yet.
                Must: canSearch && settings.Get(MiseSettings.Coles) && settings.Get(MiseSettings.ColesStore) == 0 ? "Which Coles store is yours? Products can’t be looked up until you say" : null),
            new(Starters, "Some recipes to start with?", "Only the ones you tick are added", Page, recipes > 0),
            new(Meals, "Some meals to start with?", "Pizza, say, with its parts to choose from", Page, meals > 0, IfYouLike: true),
        ];
    }

    /// <summary>Those in Foyer whom Mise doesn't know. It knows people by name, as a first sign-in finds its person. A guest isn't of the household.</summary>
    public static IReadOnlyList<HomePerson> NotHere(HomePeople home, IReadOnlyList<Person> people)
    {
        var known = people.Select(p => PeopleRules.NameKey(p.Name)).ToHashSet(StringComparer.Ordinal);
        return [.. home.Everyone.Where(p => p.Kind != PersonKind.Guest && !known.Contains(PeopleRules.NameKey(p.Name)))];
    }

    /// <summary>What was typed for someone's allergies: null for nothing typed, and none at all for "none".</summary>
    public static IReadOnlyList<string>? Said(string? typed)
    {
        var foods = PersonFormValues.Foods(typed ?? "");
        return foods.Count == 0 ? null : foods.All(f => f.ToUpperInvariant().TrimEnd('.') is "NONE" or "NO" or "NIL" or "NOTHING") ? [] : foods;
    }

    private static string Listed(IEnumerable<string> names, string and = "and") => names.ToList() is { Count: > 1 } all ? $"{string.Join(", ", all[..^1])} {and} {all[^1]}" : string.Concat(names);
}

internal static class KitchenSetupEndpoints
{
    public static void MapKitchenSetup(this IEndpointRouteBuilder app)
    {
        // Somebody Foyer knows, who eats here too. Their name, whether they're a child and their age are as Foyer has them now.
        app.MapPost("/setup/eats", async ([FromForm] Guid id, MiseApiClient api, IPeople home, ISettings settings, CancellationToken ct) =>
        {
            if ((await home.AllAsync(ct)).Find(id) is not { } them || them.Kind == PersonKind.Guest) return Back("They’re not in Foyer any more.");
            if (KitchenSetup.NotHere(new([them], ""), await api.ListPeopleAsync(ct)).Count == 0) return Back(null);
            var role = them.Kind == PersonKind.Child ? HouseholdRole.Child : HouseholdRole.Parent;
            var person = new Person { Name = them.Name, Role = role, Portion = (double)PeopleRules.DefaultPortion(role, settings), Age = PeopleRules.Age((short?)them.BirthYear, TimeProvider.System.GetUtcNow().Year) };
            return await SavedAsync(() => api.CreatePersonAsync(person, ct));
        }).RequireAuthorization(MisePolicies.Kitchen);

        app.MapPost("/setup/allergies", async ([FromForm] string id, [FromForm] string? foods, [FromForm] bool? none, MiseApiClient api, CancellationToken ct) =>
        {
            if ((await api.ListPeopleAsync(ct)).FirstOrDefault(p => p.Id == id) is not { } person) return Back("They’re not in Mise any more.");
            if ((none == true ? [] : KitchenSetup.Said(foods)) is not { } said) return Back($"Type what {person.Name} is allergic to, or press None.");
            person.Allergies.Clear();
            person.Allergies.AddRange(said);
            person.AllergiesSaid = true;
            return await SavedAsync(() => api.UpdatePersonAsync(person, ct));
        }).RequireAuthorization(MisePolicies.Kitchen);
    }

    private static async Task<IResult> SavedAsync(Func<Task> act)
    {
        try
        {
            await act();
            return Back(null);
        }
        catch (ApiValidationException e)
        {
            return Back(e.Fields.Count > 0 ? string.Join(" ", e.Fields.Values) : e.Message);
        }
    }

    private static IResult Back(string? error) => Results.Redirect(KitchenSetup.Page + (error is null ? "?saved=1" : "?error=" + Uri.EscapeDataString(error)));
}
