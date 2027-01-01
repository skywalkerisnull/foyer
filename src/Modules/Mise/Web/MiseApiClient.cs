using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Household.V1;
using Mise.Contracts.Pantry.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Products.V1;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Web;

/// <summary>
/// The web front end's only way to the data: the API's transcoded REST/JSON routes, the same surface
/// the Coles extension uses. Messages are the proto-generated types, in proto3 JSON form.
/// </summary>
public sealed class MiseApiClient(HttpClient http)
{
    private static readonly JsonParser Parser = new(JsonParser.Settings.Default.WithIgnoreUnknownFields(true));

    /// <summary>All of them, however many come in one answer. One changed meanwhile can come twice, and is kept once.</summary>
    public async Task<ListRecipesResponse> ListRecipesAsync(string? query, CancellationToken ct = default)
    {
        var url = "mise/v1/recipes?pageSize=200" + (string.IsNullOrWhiteSpace(query) ? "" : "&query=" + Uri.EscapeDataString(query.Trim()));
        var (all, seen) = (new ListRecipesResponse(), new HashSet<string>(StringComparer.Ordinal));
        for (var next = ""; ;)
        {
            var page = await SendAsync<ListRecipesResponse>(HttpMethod.Get, url + (next.Length == 0 ? "" : "&pageToken=" + Uri.EscapeDataString(next)), null, ct);
            all.Recipes.AddRange(page.Recipes.Where(r => seen.Add(r.Id)));
            next = page.NextPageToken;
            if (next.Length == 0 || page.Recipes.Count == 0) return all;
        }
    }

    public async Task<Recipe?> GetRecipeAsync(string id, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<Recipe>(HttpMethod.Get, $"mise/v1/recipes/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            return null;
        }
    }

    public Task<ListStarterRecipesResponse> ListStarterRecipesAsync(CancellationToken ct = default) =>
        SendAsync<ListStarterRecipesResponse>(HttpMethod.Get, "mise/v1/starter-recipes", null, ct);

    public Task<AddStarterRecipesResponse> AddStarterRecipesAsync(AddStarterRecipesRequest request, CancellationToken ct = default) =>
        SendAsync<AddStarterRecipesResponse>(HttpMethod.Post, "mise/v1/starter-recipes:add", request, ct);

    public Task<Recipe> CreateRecipeAsync(Recipe recipe, CancellationToken ct = default) =>
        SendAsync<Recipe>(HttpMethod.Post, "mise/v1/recipes", recipe, ct);

    public Task<Recipe> UpdateRecipeAsync(Recipe recipe, CancellationToken ct = default) =>
        SendAsync<Recipe>(HttpMethod.Put, $"mise/v1/recipes/{Uri.EscapeDataString(recipe.Id)}", recipe, ct);

    public async Task<bool> DeleteRecipeAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteRecipeResponse>(HttpMethod.Delete, $"mise/v1/recipes/{Uri.EscapeDataString(id)}", null, ct);
            return true;
        }
        catch (ApiNotFoundException)
        {
            return false;
        }
    }

    // Notes for next time, and the changes that come of them (RecipeNoteService).
    public Task<ListRecipeNotesResponse> ListRecipeNotesAsync(string recipeId, CancellationToken ct = default) =>
        SendAsync<ListRecipeNotesResponse>(HttpMethod.Get, NotesPath(recipeId), null, ct);

    public Task<RecipeNote> AddRecipeNoteAsync(string recipeId, string text, string? cookSessionId, CancellationToken ct = default) =>
        SendAsync<RecipeNote>(HttpMethod.Post, NotesPath(recipeId), new AddRecipeNoteRequest { RecipeId = recipeId, Text = text, CookSessionId = cookSessionId ?? "" }, ct);

    public Task ClearRecipeNoteAsync(string id, CancellationToken ct = default) =>
        SendAsync<ClearRecipeNoteResponse>(HttpMethod.Delete, $"mise/v1/recipe-notes/{Uri.EscapeDataString(id)}", null, ct);

    public Task<RecipeChanges> SuggestRecipeChangesAsync(string recipeId, CancellationToken ct = default) =>
        SendAsync<RecipeChanges>(HttpMethod.Post, $"{NotesPath(recipeId)}:suggest", new SuggestRecipeChangesRequest { RecipeId = recipeId }, ct);

    public Task<RecipeChanges> GetRecipeChangesAsync(string id, CancellationToken ct = default) =>
        SendAsync<RecipeChanges>(HttpMethod.Get, ChangesPath(id), null, ct);

    public Task<RecipeChanges> ApplyRecipeChangesAsync(string id, IEnumerable<int> numbers, CancellationToken ct = default) =>
        SendAsync<RecipeChanges>(HttpMethod.Post, $"{ChangesPath(id)}:apply", new ApplyRecipeChangesRequest { Id = id, Numbers = { numbers } }, ct);

    public Task DropRecipeChangesAsync(string id, CancellationToken ct = default) =>
        SendAsync<DropRecipeChangesResponse>(HttpMethod.Delete, ChangesPath(id), null, ct);

    public Task<RecipeChanges> PutBackRecipeChangesAsync(string id, CancellationToken ct = default) =>
        SendAsync<RecipeChanges>(HttpMethod.Post, $"{ChangesPath(id)}:putBack", new PutBackRecipeChangesRequest { Id = id }, ct);

    private static string NotesPath(string recipeId) => $"mise/v1/recipes/{Uri.EscapeDataString(recipeId)}/notes";

    private static string ChangesPath(string id) => $"mise/v1/recipe-changes/{Uri.EscapeDataString(id)}";

    /// <param name="step">The step it's of, from 1; 0 for the dish.</param>
    /// <param name="id">A UUID of the form's own, so one sent twice is kept once.</param>
    public async Task<RecipePhoto> AddRecipePhotoAsync(string recipeId, int step, string caption, string id, byte[] content, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<RecipePhoto>(HttpMethod.Post, $"mise/v1/recipes/{Uri.EscapeDataString(recipeId)}/photos",
                new AddRecipePhotoRequest { RecipeId = recipeId, StepNumber = step, Caption = caption, Id = id, Content = UnsafeByteOperations.UnsafeWrap(content) }, ct);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new ApiValidationException("Photos can't be kept just now. Try again in a while.", new Dictionary<string, string>());
        }
    }

    /// <summary>The JPEG as it comes, to dispose of; or none, and 404 when it isn't there or 503 when it can't be reached just now.</summary>
    public async Task<(KeptFile? File, HttpStatusCode Answer)> OpenRecipePhotoFileAsync(string id, RecipePhotoSize size, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"mise/v1/recipe-photos/{Uri.EscapeDataString(id)}/file?size={(size == RecipePhotoSize.Small ? "RECIPE_PHOTO_SIZE_SMALL" : "RECIPE_PHOTO_SIZE_LARGE")}");
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode) return (new(await response.Content.ReadAsStreamAsync(ct), "image/jpeg", response.Content.Headers.ContentLength ?? 0, response), response.StatusCode);
        using (response)
        {
            return response.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable => (null, response.StatusCode),
                HttpStatusCode.Unauthorized => throw new ApiUnauthorizedException(),
                HttpStatusCode.Forbidden => throw new ApiForbiddenException(),
                _ => throw new HttpRequestException("The API didn't give the photo.", null, response.StatusCode),
            };
        }
    }

    /// <summary>What's null stays as it is.</summary>
    public Task<RecipePhoto> UpdateRecipePhotoAsync(string id, int? step, string? caption, CancellationToken ct = default)
    {
        var request = new UpdateRecipePhotoRequest { Id = id };
        if (step is { } n) request.StepNumber = n;
        if (caption is not null) request.Caption = caption;
        return SendAsync<RecipePhoto>(HttpMethod.Patch, $"mise/v1/recipe-photos/{Uri.EscapeDataString(id)}", request, ct);
    }

    /// <summary>Those named come first, in that order; the rest follow as they were.</summary>
    public async Task<IReadOnlyList<RecipePhoto>> OrderRecipePhotosAsync(string recipeId, IEnumerable<string> photoIds, CancellationToken ct = default) =>
        (await SendAsync<OrderRecipePhotosResponse>(HttpMethod.Post, $"mise/v1/recipes/{Uri.EscapeDataString(recipeId)}/photos:order", new OrderRecipePhotosRequest { RecipeId = recipeId, PhotoIds = { photoIds } }, ct)).Photos;

    public async Task DeleteRecipePhotoAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteRecipePhotoResponse>(HttpMethod.Delete, $"mise/v1/recipe-photos/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone: the outcome the caller wanted.
        }
    }

    public async Task<Recipe> ImportRecipeAsync(string url, CancellationToken ct = default) =>
        (await SendAsync<ImportRecipeResponse>(HttpMethod.Post, "mise/v1/recipes:import", new ImportRecipeRequest { Url = url }, ct)).Draft;

    public async Task<IReadOnlyList<Ingredient>> ParseIngredientsAsync(IEnumerable<string> lines, CancellationToken ct = default)
    {
        var request = new ParseIngredientsRequest();
        // Blank lines stay: one ends a "Pick from" group.
        request.Lines.AddRange(lines.Select(l => l.Trim()));
        if (request.Lines.All(l => l.Length == 0)) return [];
        return (await SendAsync<ParseIngredientsResponse>(HttpMethod.Post, "mise/v1/ingredients:parse", request, ct)).Ingredients;
    }

    public Task<Week> GetWeekAsync(string weekStart, CancellationToken ct = default) =>
        SendAsync<Week>(HttpMethod.Get, $"mise/v1/weeks/{Uri.EscapeDataString(weekStart)}", null, ct);

    /// <summary>A meal and what's served with it.</summary>
    public async Task<IReadOnlyList<MealEntry>> ListMealEntriesAsync(string id, CancellationToken ct = default, bool withLeftovers = false) =>
        (await SendAsync<ListMealEntriesResponse>(HttpMethod.Get, $"mise/v1/meal-entries?id={Uri.EscapeDataString(id)}{(withLeftovers ? "&with_leftovers=true" : "")}", null, ct)).Entries;

    public async Task<IReadOnlyList<MealEntry>> ListMealEntriesOfRecipeAsync(string recipeId, CancellationToken ct = default) =>
        (await SendAsync<ListMealEntriesResponse>(HttpMethod.Get, $"mise/v1/meal-entries?recipe_id={Uri.EscapeDataString(recipeId)}", null, ct)).Entries;

    public Task<MealEntry> CreateMealEntryAsync(MealEntry entry, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, "mise/v1/meal-entries", entry, ct);

    /// <summary>One meal on several days at once (cooked once, each time, or from the freezer): all of it or none.</summary>
    public Task<PlanMealAcrossDaysResponse> PlanMealAcrossDaysAsync(PlanMealAcrossDaysRequest request, CancellationToken ct = default) =>
        SendAsync<PlanMealAcrossDaysResponse>(HttpMethod.Post, "mise/v1/meal-entries:planAcross", request, ct);

    public async Task DeleteMealEntryAsync(string id, CancellationToken ct = default, bool withLeftovers = false)
    {
        try
        {
            await SendAsync<DeleteMealEntryResponse>(HttpMethod.Delete, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}{(withLeftovers ? "?with_leftovers=true" : "")}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone: the outcome the caller wanted.
        }
    }

    public Task<MealEntry> VoteForMealEntryAsync(string id, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:vote", new VoteForMealEntryRequest(), ct);

    public Task<MealEntry> ChooseMealEntryAsync(string id, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:choose", new ChooseMealEntryRequest(), ct);

    public Task<MealEntry> CookMealEntryAsync(string id, CancellationToken ct = default, int? extraToFreeze = null)
    {
        var request = new CookMealEntryRequest();
        if (extraToFreeze is { } extra) request.ExtraToFreeze = extra;
        return SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:cook", request, ct);
    }

    public Task<MealEntry> SkipMealEntryAsync(string id, string reason, CancellationToken ct = default, bool withLeftovers = false) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:skip", new SkipMealEntryRequest { Reason = reason, WithLeftovers = withLeftovers }, ct);

    public Task<MealEntry> MoveMealEntryAsync(string id, string date, MealSlot slot, bool swap, string reason, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:move",
            new MoveMealEntryRequest { Date = date, Slot = slot, Swap = swap, Reason = reason }, ct);

    public Task<MealEntry> SetMealEntryEatersAsync(string id, IEnumerable<string> eaterIds, int servings, CancellationToken ct = default)
    {
        var request = new SetMealEntryEatersRequest { Servings = servings };
        request.EaterIds.AddRange(eaterIds);
        return SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:eaters", request, ct);
    }

    /// <summary>Sets what's picked from a recipe meal's pick groups; null puts the recipe's defaults back.</summary>
    public Task<MealEntry> SetMealEntryPicksAsync(string id, IEnumerable<string>? names, CancellationToken ct = default)
    {
        var request = new SetMealEntryPicksRequest();
        if (names is not null)
        {
            request.Picks = new IngredientPicks();
            request.Picks.Names.AddRange(names);
        }

        return SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:picks", request, ct);
    }

    /// <summary>Sets who's cooking a meal (person ids); empty clears it. A dish's id sets its meal's.</summary>
    public Task<MealEntry> SetMealEntryCooksAsync(string id, IEnumerable<string> personIds, CancellationToken ct = default)
    {
        var request = new SetMealEntryCooksRequest();
        request.PersonIds.AddRange(personIds);
        return SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:cooks", request, ct);
    }

    /// <summary>Sets when a meal is served (HH:mm); empty clears it. A dish's id sets its meal's.</summary>
    public Task<MealEntry> SetMealEntryServeTimeAsync(string id, string serveTime, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:serveTime",
            new SetMealEntryServeTimeRequest { ServeTime = serveTime }, ct);

    /// <summary>Cooks a meal ahead of the day it's eaten, on a day at a time (HH:mm; empty for the usual one); an empty day cooks it on its own.</summary>
    public Task<MealEntry> SetMealEntryCookAheadAsync(string id, string date, string time, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:cookAhead", new SetMealEntryCookAheadRequest { Id = id, Date = date, StartTime = time }, ct);

    /// <summary>Puts an early part of a meal on a day at a time (HH:mm); an empty day puts it back where the plan would have it.</summary>
    public Task<MealEntry> MoveMealPartAsync(string id, int number, string date, string time, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}/parts/{number}:move", new MoveMealPartRequest { Id = id, Number = number, Date = date, Time = time }, ct);

    /// <summary>Says an early part of a meal is done (just now, or <paramref name="at"/>), or not after all.</summary>
    public Task<MealEntry> SetMealPartDoneAsync(string id, int number, bool done, DateTimeOffset? at = null, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}/parts/{number}:done",
            new SetMealPartDoneRequest { Id = id, Number = number, Done = done, DoneTime = at is { } t ? Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(t) : null }, ct);

    /// <summary>Sets how heavy a planned roast is (grams) and how well done; 0 grams clears both. A dish's id sets the dish's own.</summary>
    public Task<MealEntry> SetMealEntryRoastAsync(string id, int weightGrams, Mise.Contracts.Cooking.V1.Doneness doneness, CancellationToken ct = default, bool weightOnly = false) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:roast",
            new SetMealEntryRoastRequest { WeightGrams = weightGrams, Doneness = doneness, WeightOnly = weightOnly }, ct);

    public Task<MealEntry> SetMealEntryExtraToFreezeAsync(string id, int extraToFreeze, CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:extraToFreeze",
            new SetMealEntryExtraToFreezeRequest { ExtraToFreeze = extraToFreeze }, ct);

    /// <summary>What could be cooked once for two of these days, and what was accepted (ADR-0013).</summary>
    public Task<ListCookOnceResponse> ListCookOnceAsync(string startDate, string endDate, CancellationToken ct = default) =>
        SendAsync<ListCookOnceResponse>(HttpMethod.Get, $"mise/v1/cook-once?startDate={Uri.EscapeDataString(startDate)}&endDate={Uri.EscapeDataString(endDate)}", null, ct);

    public async Task<CookOncePair> AcceptCookOnceAsync(string firstId, string laterId, string etag, CancellationToken ct = default) =>
        (await SendAsync<AcceptCookOnceResponse>(HttpMethod.Post, "mise/v1/cook-once:accept", new AcceptCookOnceRequest { FirstEntryId = firstId, LaterEntryId = laterId, Etag = etag }, ct)).Pair;

    public Task UndoCookOnceAsync(string laterId, CancellationToken ct = default) =>
        SendAsync<UndoCookOnceResponse>(HttpMethod.Post, "mise/v1/cook-once:undo", new UndoCookOnceRequest { LaterEntryId = laterId }, ct);

    public Task DeclineCookOnceAsync(string firstId, string laterId, CancellationToken ct = default) =>
        SendAsync<DeclineCookOnceResponse>(HttpMethod.Post, "mise/v1/cook-once:decline", new DeclineCookOnceRequest { FirstEntryId = firstId, LaterEntryId = laterId }, ct);

    public async Task<IReadOnlyList<FreezerBatch>> ListFreezerBatchesAsync(bool includeEmpty = false, CancellationToken ct = default) =>
        (await SendAsync<ListFreezerBatchesResponse>(HttpMethod.Get, "mise/v1/freezer-batches" + (includeEmpty ? "?includeEmpty=true" : ""), null, ct)).Batches;

    public Task<FreezerBatch> CreateFreezerBatchAsync(FreezerBatch batch, CancellationToken ct = default) =>
        SendAsync<FreezerBatch>(HttpMethod.Post, "mise/v1/freezer-batches", batch, ct);

    public Task<FreezerBatch> UpdateFreezerBatchAsync(FreezerBatch batch, CancellationToken ct = default) =>
        SendAsync<FreezerBatch>(HttpMethod.Put, $"mise/v1/freezer-batches/{Uri.EscapeDataString(batch.Id)}", batch, ct);

    public async Task DeleteFreezerBatchAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteFreezerBatchResponse>(HttpMethod.Delete, $"mise/v1/freezer-batches/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone.
        }
    }

    /// <param name="query">Words to find; then the best comes first.</param>
    /// <param name="recipeId">Only the meals it's a part of.</param>
    public async Task<IReadOnlyList<SavedMeal>> ListSavedMealsAsync(CancellationToken ct = default, string? query = null, string? recipeId = null) =>
        (await SendAsync<ListSavedMealsResponse>(HttpMethod.Get, $"mise/v1/saved-meals?query={Uri.EscapeDataString(query ?? "")}&recipeId={Uri.EscapeDataString(recipeId ?? "")}", null, ct)).SavedMeals;

    public Task<SavedMeal> AddSavedMealChoiceAsync(AddSavedMealChoiceRequest request, CancellationToken ct = default) =>
        SendAsync<SavedMeal>(HttpMethod.Post, $"mise/v1/saved-meals/{Uri.EscapeDataString(request.Id)}:addChoice", request, ct);

    /// <param name="preview">Only what it would be.</param>
    public Task<SavedMeal> JoinSavedMealsAsync(IEnumerable<string> ids, string name, bool preview, CancellationToken ct = default) =>
        SendAsync<SavedMeal>(HttpMethod.Post, "mise/v1/saved-meals:join", new JoinSavedMealsRequest { Ids = { ids }, Name = name, Preview = preview }, ct);

    public async Task<IReadOnlyList<StarterSavedMeal>> ListStarterMealsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListStarterMealsResponse>(HttpMethod.Get, "mise/v1/starter-meals", null, ct)).Starters;

    public Task<AddStarterMealsResponse> AddStarterMealsAsync(IEnumerable<string> ids, CancellationToken ct = default) =>
        SendAsync<AddStarterMealsResponse>(HttpMethod.Post, "mise/v1/starter-meals:add", new AddStarterMealsRequest { StarterIds = { ids } }, ct);

    /// <summary>Changes what was chosen for a planned meal with parts.</summary>
    public Task<SetMealEntryChosenResponse> SetMealEntryChosenAsync(string id, MealChosen chosen, CancellationToken ct = default) =>
        SendAsync<SetMealEntryChosenResponse>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:chosen", new SetMealEntryChosenRequest { Id = id, Chosen = chosen }, ct);

    public Task<SavedMeal> CreateSavedMealAsync(SavedMeal meal, CancellationToken ct = default) =>
        SendAsync<SavedMeal>(HttpMethod.Post, "mise/v1/saved-meals", meal, ct);

    public Task<SavedMeal> UpdateSavedMealAsync(SavedMeal meal, CancellationToken ct = default) =>
        SendAsync<SavedMeal>(HttpMethod.Put, $"mise/v1/saved-meals/{Uri.EscapeDataString(meal.Id)}", meal, ct);

    public async Task DeleteSavedMealAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteSavedMealResponse>(HttpMethod.Delete, $"mise/v1/saved-meals/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone.
        }
    }

    public Task<PlanSavedMealResponse> PlanSavedMealAsync(PlanSavedMealRequest request, CancellationToken ct = default) =>
        SendAsync<PlanSavedMealResponse>(HttpMethod.Post, "mise/v1/meal-entries:planSaved", request, ct);

    /// <summary>The recipes that say what pizza bases they make, by title.</summary>
    public async Task<IReadOnlyList<Recipe>> ListDoughsAsync(CancellationToken ct = default) =>
        [.. (await SendAsync<ListRecipesResponse>(HttpMethod.Get, "mise/v1/recipes?pageSize=200&doughs=true", null, ct)).Recipes.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Changes a pizza meal; <paramref name="recipeId"/> empty keeps its dough.</summary>
    public Task<MealEntry> SetMealEntryPizzaAsync(string id, MealPizza pizza, string recipeId = "", CancellationToken ct = default) =>
        SendAsync<MealEntry>(HttpMethod.Post, $"mise/v1/meal-entries/{Uri.EscapeDataString(id)}:pizza", new SetMealEntryPizzaRequest { Pizza = pizza, RecipeId = recipeId }, ct);

    public async Task<IReadOnlyList<SavedPizza>> ListSavedPizzasAsync(CancellationToken ct = default, string? savedMealId = null) =>
        (await SendAsync<ListSavedPizzasResponse>(HttpMethod.Get, "mise/v1/saved-pizzas" + (string.IsNullOrEmpty(savedMealId) ? "" : $"?savedMealId={Uri.EscapeDataString(savedMealId)}"), null, ct)).SavedPizzas;

    public Task<SavedPizza> CreateSavedPizzaAsync(SavedPizza pizza, CancellationToken ct = default) =>
        SendAsync<SavedPizza>(HttpMethod.Post, "mise/v1/saved-pizzas", pizza, ct);

    public Task<SavedPizza> UpdateSavedPizzaAsync(SavedPizza pizza, CancellationToken ct = default) =>
        SendAsync<SavedPizza>(HttpMethod.Put, $"mise/v1/saved-pizzas/{Uri.EscapeDataString(pizza.Id)}", pizza, ct);

    public async Task DeleteSavedPizzaAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteSavedPizzaResponse>(HttpMethod.Delete, $"mise/v1/saved-pizzas/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone.
        }
    }

    public async Task<IReadOnlyList<StarterPizza>> ListStarterPizzasAsync(CancellationToken ct = default) =>
        (await SendAsync<ListStarterPizzasResponse>(HttpMethod.Get, "mise/v1/starter-pizzas", null, ct)).Starters;

    public Task<AddStarterPizzasResponse> AddStarterPizzasAsync(IEnumerable<string> ids, CancellationToken ct = default) =>
        SendAsync<AddStarterPizzasResponse>(HttpMethod.Post, "mise/v1/starter-pizzas:add", new AddStarterPizzasRequest { StarterIds = { ids } }, ct);

    public async Task<IReadOnlyList<TakeawayPlace>> ListTakeawayPlacesAsync(CancellationToken ct = default) =>
        (await SendAsync<ListTakeawayPlacesResponse>(HttpMethod.Get, "mise/v1/takeaway-places", null, ct)).Places;

    public Task<TakeawayPlace> CreateTakeawayPlaceAsync(TakeawayPlace place, CancellationToken ct = default) =>
        SendAsync<TakeawayPlace>(HttpMethod.Post, "mise/v1/takeaway-places", place, ct);

    public Task<TakeawayPlace> UpdateTakeawayPlaceAsync(TakeawayPlace place, CancellationToken ct = default) =>
        SendAsync<TakeawayPlace>(HttpMethod.Put, $"mise/v1/takeaway-places/{Uri.EscapeDataString(place.Id)}", place, ct);

    public async Task DeleteTakeawayPlaceAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteTakeawayPlaceResponse>(HttpMethod.Delete, $"mise/v1/takeaway-places/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone.
        }
    }

    public async Task<IReadOnlyList<ProductLink>> ListProductLinksAsync(CancellationToken ct = default) =>
        (await SendAsync<ListProductLinksResponse>(HttpMethod.Get, "mise/v1/product-links", null, ct)).Links;

    /// <summary>The recipes' ingredients with no product, and what each link covers.</summary>
    public Task<GetProductCoverageResponse> GetProductCoverageAsync(CancellationToken ct = default) =>
        SendAsync<GetProductCoverageResponse>(HttpMethod.Get, "mise/v1/product-links:coverage", null, ct);

    /// <summary>Stops suggesting a link's product for <paramref name="ingredient"/>, or starts again.</summary>
    public Task SetProductNotSameAsync(string ingredient, string linkId, bool notSame, CancellationToken ct = default) =>
        SendAsync<SetProductNotSameResponse>(HttpMethod.Post, "mise/v1/product-links:notSame", new SetProductNotSameRequest { Ingredient = ingredient, LinkId = linkId, NotSame = notSame }, ct);

    /// <summary>Coles products for <paramref name="query"/>, the likeliest first.</summary>
    public Task<SearchProductsResponse> SearchProductsAsync(string query, CancellationToken ct = default) =>
        SendAsync<SearchProductsResponse>(HttpMethod.Get, "mise/v1/products:search?query=" + Uri.EscapeDataString(query), null, ct);

    public Task<ProductLink> CreateProductLinkAsync(ProductLink link, CancellationToken ct = default) =>
        SendAsync<ProductLink>(HttpMethod.Post, "mise/v1/product-links", link, ct);

    public Task<ProductLink> UpdateProductLinkAsync(ProductLink link, CancellationToken ct = default) =>
        SendAsync<ProductLink>(HttpMethod.Put, $"mise/v1/product-links/{Uri.EscapeDataString(link.Id)}", link, ct);

    public async Task DeleteProductLinkAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteProductLinkResponse>(HttpMethod.Delete, $"mise/v1/product-links/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone.
        }
    }

    public async Task<IReadOnlyList<PantryItem>> ListPantryItemsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListPantryItemsResponse>(HttpMethod.Get, "mise/v1/pantry-items", null, ct)).Items;

    public Task<PantryItem> CreatePantryItemAsync(PantryItem item, CancellationToken ct = default) =>
        SendAsync<PantryItem>(HttpMethod.Post, "mise/v1/pantry-items", item, ct);

    public Task<PantryItem> UpdatePantryItemAsync(PantryItem item, CancellationToken ct = default) =>
        SendAsync<PantryItem>(HttpMethod.Put, $"mise/v1/pantry-items/{Uri.EscapeDataString(item.Id)}", item, ct);

    public async Task DeletePantryItemAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeletePantryItemResponse>(HttpMethod.Delete, $"mise/v1/pantry-items/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone.
        }
    }

    public async Task<MatchRecipesResponse> MatchRecipesAsync(IEnumerable<string> ingredients, CancellationToken ct = default)
    {
        var query = string.Join('&', ingredients.Select(i => "ingredients=" + Uri.EscapeDataString(i)));
        return await SendAsync<MatchRecipesResponse>(HttpMethod.Get, "mise/v1/recipes:match?" + query, null, ct);
    }

    public async Task<IReadOnlyList<RoastProfile>> ListRoastProfilesAsync(CancellationToken ct = default) =>
        (await SendAsync<ListRoastProfilesResponse>(HttpMethod.Get, "mise/v1/roast-profiles", null, ct)).Profiles;

    public async Task<RoastProfile?> GetRoastProfileAsync(string id, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<RoastProfile>(HttpMethod.Get, $"mise/v1/roast-profiles/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            return null;
        }
    }

    public Task<RoastProfile> CreateRoastProfileAsync(RoastProfile profile, CancellationToken ct = default) =>
        SendAsync<RoastProfile>(HttpMethod.Post, "mise/v1/roast-profiles", profile, ct);

    public Task<RoastProfile> UpdateRoastProfileAsync(RoastProfile profile, CancellationToken ct = default) =>
        SendAsync<RoastProfile>(HttpMethod.Put, $"mise/v1/roast-profiles/{Uri.EscapeDataString(profile.Id)}", profile, ct);

    public async Task DeleteRoastProfileAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteRoastProfileResponse>(HttpMethod.Delete, $"mise/v1/roast-profiles/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
        }
    }

    public Task<RoastPlan> PlanRoastAsync(string profileId, int weightGrams, Doneness doneness, DateTimeOffset? serveTime, CancellationToken ct = default)
    {
        var url = $"mise/v1/roast-profiles/{Uri.EscapeDataString(profileId)}:plan?weightGrams={weightGrams}&doneness={CookingReflection.Descriptor.FindTypeByName<Google.Protobuf.Reflection.EnumDescriptor>("Doneness").FindValueByNumber((int)doneness).Name}";
        if (serveTime is { } serve) url += "&serveTime=" + Uri.EscapeDataString(serve.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
        return SendAsync<RoastPlan>(HttpMethod.Get, url, null, ct);
    }

    public Task<CookPlan> GetCookPlanAsync(string recipeId, int servings, int weightGrams, Doneness doneness,
        DateTimeOffset? serveTime, DateTimeOffset? startTime, CancellationToken ct = default, string? mealEntryId = null, int dishServings = 0,
        IngredientPicks? picks = null, IReadOnlyList<DishPicks>? dishPicks = null, IReadOnlyList<AdHocDish>? extraDishes = null, int startPart = 0, bool onlyThis = false)
    {
        // Picks for the meal's dishes, and dishes cooked with it, can't ride in a query string: the same call as a POST.
        if ((dishPicks is { Count: > 0 } && !string.IsNullOrEmpty(mealEntryId)) || extraDishes is { Count: > 0 })
        {
            var body = new GetCookPlanRequest
            {
                RecipeId = recipeId, Servings = servings, WeightGrams = weightGrams, Doneness = doneness, MealEntryId = mealEntryId ?? "", DishServings = dishServings, Picks = picks, StartPart = startPart, OnlyThisRecipe = onlyThis,
                ServeTime = serveTime is { } s ? Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(s) : null,
                StartTime = startTime is { } t ? Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(t) : null,
            };
            if (!string.IsNullOrEmpty(mealEntryId)) body.DishPicks.AddRange(dishPicks ?? []);
            body.ExtraDishes.AddRange(extraDishes ?? []);
            return SendAsync<CookPlan>(HttpMethod.Post, $"mise/v1/recipes/{Uri.EscapeDataString(recipeId)}/cook-plan", body, ct);
        }

        static string Rfc3339(DateTimeOffset t) =>
            Uri.EscapeDataString(t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
        var url = $"mise/v1/recipes/{Uri.EscapeDataString(recipeId)}/cook-plan?servings={servings}&weightGrams={weightGrams}&doneness={CookingReflection.Descriptor.FindTypeByName<Google.Protobuf.Reflection.EnumDescriptor>("Doneness").FindValueByNumber((int)doneness).Name}";
        if (serveTime is { } serve) url += "&serveTime=" + Rfc3339(serve);
        if (startTime is { } start) url += "&startTime=" + Rfc3339(start);
        if (!string.IsNullOrEmpty(mealEntryId)) url += $"&mealEntryId={Uri.EscapeDataString(mealEntryId)}&dishServings={dishServings}";
        if (startPart > 0) url += $"&startPart={startPart}";
        if (onlyThis) url += "&onlyThisRecipe=true";
        // Nothing picked still has to say so: one blank name, which matches no line.
        if (picks is not null) url += string.Concat((picks.Names.Count == 0 ? [""] : picks.Names).Select(n => "&picks.names=" + Uri.EscapeDataString(n)));
        return SendAsync<CookPlan>(HttpMethod.Get, url, null, ct);
    }

    public Task<CookSession> StartCookSessionAsync(StartCookSessionRequest request, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, "mise/v1/cook-sessions", request, ct);

    /// <summary>The session, or null when there is no such session.</summary>
    public async Task<CookSession?> GetCookSessionAsync(string id, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<CookSession>(HttpMethod.Get, $"mise/v1/cook-sessions/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The active sessions started in the last 24 hours, newest first.</summary>
    public async Task<IReadOnlyList<CookSession>> ListCookSessionsAsync(CancellationToken ct = default) =>
        (await SendAsync<ListCookSessionsResponse>(HttpMethod.Get, "mise/v1/cook-sessions", null, ct)).Sessions;

    public Task<CookSession> JoinCookSessionAsync(string id, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, $"mise/v1/cook-sessions/{Uri.EscapeDataString(id)}:join", new JoinCookSessionRequest { Id = id }, ct);

    public Task<CookSession> ClaimCookStepAsync(string id, int number, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, $"{Session(id)}/steps/{number}:claim", new ClaimCookStepRequest { SessionId = id, Number = number }, ct);

    public Task<CookSession> ReleaseCookStepAsync(string id, int number, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, $"{Session(id)}/steps/{number}:release", new ReleaseCookStepRequest { SessionId = id, Number = number }, ct);

    public Task<CookSession> CompleteCookStepAsync(string id, int number, bool reopen, CancellationToken ct = default, DateTimeOffset? at = null) =>
        SendAsync<CookSession>(HttpMethod.Post, $"{Session(id)}/steps/{number}:complete",
            new CompleteCookStepRequest { SessionId = id, Number = number, Reopen = reopen, DoneTime = at is { } t ? Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(t) : null }, ct);

    public Task<CookSession> TickCookIngredientAsync(string id, int index, bool ticked, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, $"{Session(id)}/ingredients/{index}:tick",
            new TickCookIngredientRequest { SessionId = id, Index = index, Ticked = ticked }, ct);

    /// <summary>Starts (or resumes, or restarts) a timer: give <paramref name="timerId"/>, or <paramref name="step"/>, or a
    /// <paramref name="label"/> and <paramref name="minutes"/> for a free timer.</summary>
    public Task<CookSession> StartCookTimerAsync(string id, string? timerId, int? step, string? label, int? minutes, CancellationToken ct = default)
    {
        var request = new StartCookTimerRequest { SessionId = id, TimerId = timerId ?? "", StepNumber = step ?? 0, Label = label ?? "", Minutes = minutes ?? 0 };
        return SendAsync<CookSession>(HttpMethod.Post, $"{Session(id)}/timers:start", request, ct);
    }

    public Task<CookSession> PauseCookTimerAsync(string id, string timerId, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, $"{Session(id)}/timers/{Uri.EscapeDataString(timerId)}:pause",
            new PauseCookTimerRequest { SessionId = id, TimerId = timerId }, ct);

    public Task<CookSession> ResetCookTimerAsync(string id, string timerId, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, $"{Session(id)}/timers/{Uri.EscapeDataString(timerId)}:reset",
            new ResetCookTimerRequest { SessionId = id, TimerId = timerId }, ct);

    /// <param name="seconds">0 for the home's usual.</param>
    public Task<CookSession> AddCookTimerTimeAsync(string id, string timerId, int seconds, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, $"mise/v1/cook-sessions/{Uri.EscapeDataString(id)}/timers/{Uri.EscapeDataString(timerId)}:addTime",
            new AddCookTimerTimeRequest { SessionId = id, TimerId = timerId, Seconds = seconds }, ct);

    public Task<CookSession> StopCookTimerAsync(string id, string timerId, CancellationToken ct = default) =>
        SendAsync<CookSession>(HttpMethod.Post, $"{Session(id)}/timers/{Uri.EscapeDataString(timerId)}:stop",
            new StopCookTimerRequest { SessionId = id, TimerId = timerId }, ct);

    public Task<CookSession> FinishCookSessionAsync(string id, bool markCooked, int freeze, int perContainer, string part, string note, CancellationToken ct = default, bool laterNotFrozen = false, string noteRecipe = "") =>
        SendAsync<CookSession>(HttpMethod.Post, $"mise/v1/cook-sessions/{Uri.EscapeDataString(id)}:finish",
            new FinishCookSessionRequest { Id = id, MarkCooked = markCooked, FreezePortions = freeze, FreezePortionsPerContainer = perContainer, FreezePart = part, Note = note, LaterNotFrozen = laterNotFrozen, NoteRecipeId = noteRecipe }, ct);

    private static string Session(string id) => $"mise/v1/cook-sessions/{Uri.EscapeDataString(id)}";

    // Kitchen timers (KitchenTimerService): the household's free-form countdowns.
    public Task<ListKitchenTimersResponse> ListKitchenTimersAsync(CancellationToken ct = default) =>
        SendAsync<ListKitchenTimersResponse>(HttpMethod.Get, "mise/v1/kitchen-timers", null, ct);

    public Task<KitchenTimer> CreateKitchenTimerAsync(string label, int seconds, string? cookSessionId, CancellationToken ct = default) =>
        SendAsync<KitchenTimer>(HttpMethod.Post, "mise/v1/kitchen-timers",
            new CreateKitchenTimerRequest { Label = label, DurationSeconds = seconds, CookSessionId = cookSessionId ?? "" }, ct);

    public Task<KitchenTimer> PauseKitchenTimerAsync(string id, CancellationToken ct = default) =>
        SendAsync<KitchenTimer>(HttpMethod.Post, $"{TimerPath(id)}:pause", new PauseKitchenTimerRequest { Id = id }, ct);

    public Task<KitchenTimer> ResumeKitchenTimerAsync(string id, CancellationToken ct = default) =>
        SendAsync<KitchenTimer>(HttpMethod.Post, $"{TimerPath(id)}:resume", new ResumeKitchenTimerRequest { Id = id }, ct);

    public Task<KitchenTimer> AddKitchenTimerTimeAsync(string id, int seconds, CancellationToken ct = default) =>
        SendAsync<KitchenTimer>(HttpMethod.Post, $"{TimerPath(id)}:addTime", new AddKitchenTimerTimeRequest { Id = id, Seconds = seconds }, ct);

    public Task<KitchenTimer> DismissKitchenTimerAsync(string id, CancellationToken ct = default) =>
        SendAsync<KitchenTimer>(HttpMethod.Post, $"{TimerPath(id)}:dismiss", new DismissKitchenTimerRequest { Id = id }, ct);

    private static string TimerPath(string id) => $"mise/v1/kitchen-timers/{Uri.EscapeDataString(id)}";

    public Task<ShoppingList> GetShoppingListAsync(string weekStart, CancellationToken ct = default) =>
        SendAsync<ShoppingList>(HttpMethod.Get, $"mise/v1/weeks/{Uri.EscapeDataString(weekStart)}/shopping-list", null, ct);

    public Task SetShoppingItemsCheckedAsync(string weekStart, IEnumerable<string> keys, bool isChecked, CancellationToken ct = default) =>
        SendAsync<SetShoppingItemCheckedResponse>(HttpMethod.Post, $"mise/v1/weeks/{Uri.EscapeDataString(weekStart)}/shopping-list:check",
            new SetShoppingItemCheckedRequest { WeekStart = weekStart, Keys = { keys }, Checked = isChecked }, ct);

    /// <summary>A week's list, or some days'.</summary>
    public Task<ShoppingList> GetShoppingListAsync(ShopList list, CancellationToken ct = default) =>
        list.IsWeek ? GetShoppingListAsync(list.Text, ct) : GetShoppingDaysAsync(list.Days, ct);

    /// <summary>The list for some days; from today, and as far as the home looks, when they're left out.</summary>
    public Task<ShoppingList> GetShoppingDaysAsync(ShoppingDays? days = null, CancellationToken ct = default) =>
        SendAsync<ShoppingList>(HttpMethod.Get, $"mise/v1/shopping-days?days.fromDate={Uri.EscapeDataString(days?.FromDate ?? "")}&days.untilDate={Uri.EscapeDataString(days?.UntilDate ?? "")}", null, ct);

    /// <summary>Ticks items off a list, or unticks them. <paramref name="seen"/> is what they showed; <paramref name="made"/> when it was done, if that was before now.</summary>
    public Task CheckShoppingAsync(ShopList list, IEnumerable<string> keys, bool isChecked, IEnumerable<string>? seen = null, DateTimeOffset? made = null, CancellationToken ct = default) => list.IsWeek
        ? SendAsync<SetShoppingItemCheckedResponse>(HttpMethod.Post, $"mise/v1/weeks/{list.Text}/shopping-list:check",
            new SetShoppingItemCheckedRequest { WeekStart = list.Text, Keys = { keys }, Checked = isChecked, Seen = { seen ?? [] }, MadeTime = Stamp(made) }, ct)
        : SendAsync<CheckShoppingDaysResponse>(HttpMethod.Post, "mise/v1/shopping-days:check",
            new CheckShoppingDaysRequest { Days = list.Days, Keys = { keys }, Checked = isChecked, Seen = { seen ?? [] }, MadeTime = Stamp(made) }, ct);

    private static Google.Protobuf.WellKnownTypes.Timestamp? Stamp(DateTimeOffset? at) => at is { } t ? Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(t) : null;

    /// <summary>Done shopping: everything left is got, or only what's ticked.</summary>
    public Task FinishShoppingAsync(ShopList list, bool onlyTicked, CancellationToken ct = default) => list.IsWeek
        ? SendAsync<SetShoppingListShoppedResponse>(HttpMethod.Post, $"mise/v1/weeks/{list.Text}/shopping-list:shopped", new SetShoppingListShoppedRequest { WeekStart = list.Text, Shopped = true, OnlyTicked = onlyTicked }, ct)
        : SendAsync<FinishShoppingDaysResponse>(HttpMethod.Post, "mise/v1/shopping-days:finish", new FinishShoppingDaysRequest { Days = list.Days, OnlyTicked = onlyTicked }, ct);

    /// <summary>The address that adds what's still to send to the Coles trolley, remembered as sent.</summary>
    public async Task<string> SendToColesAsync(ShopList list, bool again, CancellationToken ct = default) => list.IsWeek
        ? (await SendToColesAsync(list.Text, again, ct)).Url
        : (await SendAsync<SendShoppingDaysToColesResponse>(HttpMethod.Post, "mise/v1/shopping-days:sendToColes", new SendShoppingDaysToColesRequest { Days = list.Days, Again = again }, ct)).Url;

    public async Task<ShoppingStart> StartShoppingAgainAsync(ShopList list, ShoppingStartKind kind, CancellationToken ct = default)
    {
        var request = new StartShoppingAgainRequest { Kind = kind };
        if (list.IsWeek) request.WeekStart = list.Text; else request.Days = list.Days;
        return (await SendAsync<StartShoppingAgainResponse>(HttpMethod.Post, "mise/v1/shopping-starts", request, ct)).Start;
    }

    public Task UndoStartShoppingAgainAsync(int number, CancellationToken ct = default) =>
        SendAsync<UndoStartShoppingAgainResponse>(HttpMethod.Post, $"mise/v1/shopping-starts/{number}:undo", new UndoStartShoppingAgainRequest { Number = number }, ct);

    public Task SetShoppingListShoppedAsync(string weekStart, bool shopped, CancellationToken ct = default) =>
        SendAsync<SetShoppingListShoppedResponse>(HttpMethod.Post, $"mise/v1/weeks/{Uri.EscapeDataString(weekStart)}/shopping-list:shopped",
            new SetShoppingListShoppedRequest { WeekStart = weekStart, Shopped = shopped }, ct);

    public Task<GetWeekStartResponse> GetWeekStartAsync(CancellationToken ct = default) => SendAsync<GetWeekStartResponse>(HttpMethod.Get, "mise/v1/week-start", null, ct);

    /// <summary>What starting weeks on that day would do.</summary>
    public Task<PreviewWeekStartResponse> PreviewWeekStartAsync(string starts, CancellationToken ct = default) =>
        SendAsync<PreviewWeekStartResponse>(HttpMethod.Get, $"mise/v1/week-start/{Uri.EscapeDataString(starts)}", null, ct);

    public Task<ChangeWeekStartResponse> ChangeWeekStartAsync(string starts, int number, IEnumerable<string> begun, CancellationToken ct = default) =>
        SendAsync<ChangeWeekStartResponse>(HttpMethod.Post, "mise/v1/week-start", new ChangeWeekStartRequest { Starts = starts, Number = number, Begun = { begun } }, ct);

    /// <summary>The address that adds what's still to send to the Coles trolley, remembered as sent.</summary>
    public Task<SendToColesResponse> SendToColesAsync(string weekStart, bool again, CancellationToken ct = default) =>
        SendAsync<SendToColesResponse>(HttpMethod.Post, $"mise/v1/weeks/{Uri.EscapeDataString(weekStart)}/shopping-list:sendToColes",
            new SendToColesRequest { WeekStart = weekStart, Again = again }, ct);

    public async Task<IReadOnlyList<Person>> ListPeopleAsync(CancellationToken ct = default) =>
        (await SendAsync<ListPeopleResponse>(HttpMethod.Get, "mise/v1/people", null, ct)).People;

    public async Task<Person?> GetPersonAsync(string id, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<Person>(HttpMethod.Get, $"mise/v1/people/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            return null;
        }
    }

    public Task<Person> CreatePersonAsync(Person person, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, "mise/v1/people", person, ct);

    public Task<Person> UpdatePersonAsync(Person person, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Put, $"mise/v1/people/{Uri.EscapeDataString(person.Id)}", person, ct);

    public async Task DeletePersonAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeletePersonResponse>(HttpMethod.Delete, $"mise/v1/people/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone.
        }
    }

    /// <summary>The caller's person, linked first if needed. Pass a token when there is no session yet (at sign-in).</summary>
    public Task<Person> ClaimMyPersonAsync(CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, "mise/v1/people:claim", new ClaimMyPersonRequest(), ct);

    public Task<Person> UnlinkPersonAsync(string id, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, $"mise/v1/people/{Uri.EscapeDataString(id)}:unlink", new UnlinkPersonRequest(), ct);

    public Task<Person> LinkPersonAsync(string id, string fromPersonId, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, $"mise/v1/people/{Uri.EscapeDataString(id)}:link", new LinkPersonRequest { FromPersonId = fromPersonId }, ct);

    public Task<Person> MergePeopleAsync(string id, string otherId, CancellationToken ct = default) =>
        SendAsync<Person>(HttpMethod.Post, $"mise/v1/people/{Uri.EscapeDataString(id)}:merge", new MergePeopleRequest { OtherId = otherId }, ct);

    public Task<Absence> SetAbsenceAsync(Absence absence, CancellationToken ct = default) =>
        SendAsync<Absence>(HttpMethod.Post, "mise/v1/absences", absence, ct);

    public Task ClearAbsenceAsync(string personId, string date, MealSlot slot, CancellationToken ct = default) =>
        SendAsync<ClearAbsenceResponse>(HttpMethod.Post, "mise/v1/absences:clear", new ClearAbsenceRequest { PersonId = personId, Date = date, Slot = slot }, ct);

    public async Task<IReadOnlyList<Absence>> ListAbsencesAsync(string start, string end, CancellationToken ct = default) =>
        (await SendAsync<ListAbsencesResponse>(HttpMethod.Get,
            $"mise/v1/absences?startDate={Uri.EscapeDataString(start)}&endDate={Uri.EscapeDataString(end)}", null, ct)).Absences;

    /// <summary>How many recipes one food-warnings GET asks about, so its query stays well inside the server's request line limit.</summary>
    private const int FoodWarningsBatch = 40;

    /// <summary>
    /// Allergy and dislike warnings for the recipes, for the given people or, when none are given, everyone. Many recipes
    /// are asked about in batches (one GET each), so the query never outgrows the request line (414).
    /// </summary>
    public async Task<IReadOnlyList<FoodWarning>> ListFoodWarningsAsync(IEnumerable<string> recipeIds, IEnumerable<string>? personIds, CancellationToken ct = default)
    {
        var people = string.Concat((personIds ?? []).Select(id => "&personIds=" + Uri.EscapeDataString(id)));
        var warnings = new List<FoodWarning>();
        foreach (var batch in recipeIds.Chunk(FoodWarningsBatch))
        {
            var query = string.Join('&', batch.Select(id => "recipeIds=" + Uri.EscapeDataString(id))) + people;
            warnings.AddRange((await SendAsync<ListFoodWarningsResponse>(HttpMethod.Get, "mise/v1/food-warnings?" + query, null, ct)).Warnings);
        }

        return warnings;
    }

    /// <summary>Whether to offer Lumen in cook mode. Not when that can't be told at once: cooking never waits for it.</summary>
    public async Task<CookHelpOffer> OffersCookHelpAsync(CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            return await SendAsync<CookHelpOffer>(HttpMethod.Get, "mise/v1/cook-help", null, limit.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is (HttpRequestException or OperationCanceledException or ApiForbiddenException or ApiNotFoundException or ApiUnauthorizedException or ApiValidationException))
        {
            return new();
        }
    }

    /// <summary>What they asked in a cook that's over, when the home keeps it. Null when there's nothing, or that can't be told at once.</summary>
    public async Task<CookHelp?> KeptCookHelpAsync(string sessionId, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            return await GetCookHelpAsync(sessionId, limit.Token) is { Questions.Count: > 0 } help ? help : null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is (HttpRequestException or OperationCanceledException or ApiForbiddenException or ApiUnauthorizedException or ApiValidationException))
        {
            return null;
        }
    }

    public async Task<CookHelp?> GetCookHelpAsync(string sessionId, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<CookHelp>(HttpMethod.Get, $"{Session(sessionId)}/help", null, ct);
        }
        catch (ApiNotFoundException)
        {
            return null;
        }
    }

    public Task<CookPhoto> AddCookPhotoAsync(string sessionId, byte[] content, CancellationToken ct = default) =>
        SendAsync<CookPhoto>(HttpMethod.Post, $"{Session(sessionId)}/help/photos", new AddCookPhotoRequest { SessionId = sessionId, Content = UnsafeByteOperations.UnsafeWrap(content) }, ct);

    /// <summary>The JPEG; null when it isn't there, or isn't theirs.</summary>
    public async Task<byte[]?> GetCookPhotoFileAsync(string id, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"mise/v1/cook-help/photos/{Uri.EscapeDataString(id)}/file", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task DeleteCookPhotoAsync(string id, CancellationToken ct = default)
    {
        try
        {
            await SendAsync<DeleteCookPhotoResponse>(HttpMethod.Delete, $"mise/v1/cook-help/photos/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiNotFoundException)
        {
            // Already gone: the outcome the caller wanted.
        }
    }

    public Task<CookQuestionPreview> PreviewCookQuestionAsync(string sessionId, int step, string text, string photoId, CancellationToken ct = default) =>
        SendAsync<CookQuestionPreview>(HttpMethod.Post, $"{Session(sessionId)}/help:preview", new PreviewCookQuestionRequest { SessionId = sessionId, StepNumber = step, Text = text, PhotoId = photoId }, ct);

    /// <summary>Waits for the answer, and gives null when that takes longer than a request may: it's still coming.</summary>
    public async Task<CookHelp?> AskCookHelpAsync(string sessionId, int step, string text, string photoId, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<CookHelp>(HttpMethod.Post, $"{Session(sessionId)}/help:ask", new AskCookHelpRequest { SessionId = sessionId, StepNumber = step, Text = text, PhotoId = photoId }, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public Task<CookHelp> AnswerCookDraftAsync(string id, bool accept, CancellationToken ct = default) =>
        SendAsync<CookHelp>(HttpMethod.Post, $"mise/v1/cook-help/drafts/{Uri.EscapeDataString(id)}:answer", new AnswerCookDraftRequest { Id = id, Accept = accept }, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, IMessage? body, CancellationToken ct) where T : IMessage, new()
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = new StringContent(JsonFormatter.Default.Format(body), Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized: throw new ApiUnauthorizedException();
            case HttpStatusCode.Forbidden: throw new ApiForbiddenException();
            case HttpStatusCode.NotFound: throw new ApiNotFoundException();
            case HttpStatusCode.BadRequest: throw ToValidation(text);
        }

        response.EnsureSuccessStatusCode();
        return Parser.Parse<T>(text.Length == 0 ? "{}" : text);
    }

    /// <summary>Reads google.rpc.Status JSON, pulling BadRequest field violations out of its details.</summary>
    private static ApiValidationException ToValidation(string json)
    {
        var fields = new Dictionary<string, string>();
        var message = "The request was invalid.";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } msg) message = msg;
            if (doc.RootElement.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (!detail.TryGetProperty("fieldViolations", out var violations)) continue;
                    foreach (var v in violations.EnumerateArray())
                    {
                        var field = v.TryGetProperty("field", out var f) ? f.GetString() ?? "" : "";
                        var description = v.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                        fields[field] = description;
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return new ApiValidationException(message, fields);
    }
}
