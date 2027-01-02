using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Mise.Contracts.Recipes.V1;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Household.V1;
using Mise.Contracts.Pantry.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Products.V1;
using Mise.Server.Auth;
using Mise.Server.Coles;
using Mise.Server.Household;
using Mise.Server.Plans;
using Mise.Server.Recipes;
using Mise.Server.Web.Components.Cooking;
using Mise.Server.Web.Components.Household;
using Mise.Server.Web.Components.Partials;
using Mise.Server.Web.Components.Plan;

namespace Mise.Server.Web;

/// <summary>Non-page endpoints of the web front end: htmx fragments and plain form posts.</summary>
internal static class WebEndpoints
{
    public static void MapWebEndpoints(this IEndpointRouteBuilder app)
    {
        // htmx: live search results.
        app.MapGet("/recipes/_results", async (string? q, MiseApiClient api, CancellationToken ct) =>
            new RazorComponentResult<RecipeResults>(new { Recipes = (await api.ListRecipesAsync(q, ct)).Recipes, Query = q, Saved = await api.ListSavedMealsAsync(ct) }));

        // htmx: ingredients rescaled to a different number of servings.
        app.MapGet("/recipes/{id}/_ingredients", async Task<IResult> (string id, int? servings, string? eaters, string? makes, string? batches, MiseApiClient api, ISettings settings, CancellationToken ct) =>
        {
            var recipe = await api.GetRecipeAsync(id, ct);
            if (recipe is null) return Results.NotFound();
            var people = await api.ListPeopleAsync(ct);
            var eating = RecipeEatersQuery.Parse(eaters, people);
            var shown = RecipeEatersQuery.Shown(recipe, servings, people, eating, makes, batches);
            var factor = recipe.Servings < 1 ? 1d : (double)shown / recipe.Servings;
            IReadOnlyList<FoodWarning> warnings = people.Count == 0 || eating.Count == 0 ? [] : await api.ListFoodWarningsAsync([recipe.Id], eating, ct);
            var roast = recipe.RoastProfileId.Length > 0 ? await api.GetRoastProfileAsync(recipe.RoastProfileId, ct) : null;
            return new RazorComponentResult<ScaledRecipe>(new { Recipe = recipe, Factor = factor, Warnings = warnings, Profile = roast, Inches = settings.Inches() });
        });

        // htmx: the start sheet over the recipe page (the /recipes/{id}/prep page is its no-JS form), and its form,
        // re-rendered whole from its fields on every change (errors and hints depend on them, not only the preview). Any member may cook.
        app.MapGet("/recipes/{id}/_prep", async Task<IResult> (string id, [AsParameters] StartCookingQuery query, HttpContext http, MiseApiClient api, TimeProvider clock,
            IZones zones, CancellationToken ct) =>
        {
            var model = await StartCookingModel.LoadAsync(api, id, query, clock.GetUtcNow(), zones.Home, CookWays.For(http), ct);
            return model is null ? Results.NotFound() : new RazorComponentResult<StartCookingPanel>(new { Model = model, Open = false });
        });
        app.MapGet("/recipes/{id}/_prep-sheet", async Task<IResult> (string id, [AsParameters] StartCookingQuery query, HttpContext http, MiseApiClient api, TimeProvider clock,
            IZones zones, CancellationToken ct) =>
        {
            var model = await StartCookingModel.LoadAsync(api, id, query, clock.GetUtcNow(), zones.Home, CookWays.For(http), ct);
            return model is null ? Results.NotFound() : new RazorComponentResult<StartCookingSheet>(new { Model = model });
        });

        // htmx: preview of how the ingredient lines parse. Antiforgery-checked: it carries form data.
        app.MapPost("/recipes/_parse", async ([FromForm(Name = "Form.IngredientsText")] string? text, [FromForm(Name = "Form.AmountStep")] string? step, HttpRequest request, MiseApiClient api, CancellationToken ct) =>
            new RazorComponentResult<IngredientsRead>(new
            {
                Ingredients = await api.ParseIngredientsAsync(RecipeForm.Lines(text ?? "").Take(400), ct), Choices = IngredientChoices.In(text ?? ""),
                StepCount = StepsIn(request.Form),
                Step = int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0,
            })).RequireAuthorization(MisePolicies.Recipes).WithMetadata(new OnlyReadsAttribute("Works it out, and keeps nothing."));

        // htmx: "Make this a choice" under the ingredients, which come back with that line rewritten. Nothing is saved.
        app.MapPost("/recipes/_choice", async ([FromForm(Name = "Form.IngredientsText")] string? text, [FromForm(Name = "Form.Command")] string? command, HttpRequest request, MiseApiClient api, CancellationToken ct) =>
        {
            var form = new RecipeForm { IngredientsText = text ?? "", Command = command };
            form.ApplyCommand();
            return new RazorComponentResult<IngredientsBox>(new
            {
                Text = form.IngredientsText, Ingredients = await api.ParseIngredientsAsync(RecipeForm.Lines(form.IngredientsText).Take(400), ct), StepCount = StepsIn(request.Form),
            });
        }).RequireAuthorization(MisePolicies.Recipes).WithMetadata(new OnlyReadsAttribute("Works it out, and keeps nothing."));

        app.MapPost("/recipes/starters", async ([FromForm] string[]? starter, [FromForm] string? products, [FromForm] bool? setup, MiseApiClient api, CancellationToken ct) =>
        {
            if (starter is not { Length: > 0 }) return Results.Redirect("/mise/recipes/starters" + (setup == true ? "?setup=true" : ""));
            await api.AddStarterRecipesAsync(new AddStarterRecipesRequest { StarterIds = { starter }, WithoutProducts = products is null }, ct);
            return Results.Redirect(setup == true ? KitchenSetup.Page : "/mise/recipes");
        }).RequireAuthorization(MisePolicies.Recipes);

        app.MapPost("/recipes/{id}/delete", async (string id, [FromForm] string? confirm, MiseApiClient api, CancellationToken ct) =>
        {
            if (confirm != "yes") return Results.Redirect($"/mise/recipes/{Uri.EscapeDataString(id)}/edit");
            await api.DeleteRecipeAsync(id, ct);
            return Results.Redirect("/mise/recipes");
        }).RequireAuthorization(MisePolicies.Recipes);

        app.MapPlanEndpoints();
    }

    /// <summary>
    /// Plan and shopping actions. Each is a plain form post that redirects back to the page; when htmx sent it
    /// (HX-Request), the affected fragment is returned instead for an in-place swap.
    /// </summary>
    private static void MapPlanEndpoints(this IEndpointRouteBuilder app)
    {
        // Which days the plan opens on: a plain post that this device remembers. Anyone's own choice, so it needs only the fallback policy.
        app.MapPost("/plan/range", async Task<IResult> ([FromForm] string? range, HttpContext http, MiseApiClient api, TimeProvider clock, CancellationToken ct) =>
        {
            var choice = PlanRanges.Parse(range);
            http.Response.Cookies.Append(PlanRanges.CookieName, PlanRanges.Name(choice), ChoiceCookie.Options(http.Request.IsHttps, clock.GetUtcNow()));
            if (!IsHtmx(http)) return Results.Redirect("/mise/plan");
            http.Response.Headers["HX-Replace-Url"] = "/mise/plan";
            return new RazorComponentResult<PlanBody>(new
            {
                Model = await PlanLoader.LoadAsync(api, null, Today(http), PlanMay.Of(http.User), PlanWays.For(http), null, ct, SignedIn.Name(http.User), null, choice),
            });
        }).WithMetadata(new OnlyReadsAttribute("Kept in this browser alone."));

        app.MapGet("/plan/{week}/_add", async (string week, [AsParameters] AddMealQuery query, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var model = await AddMealModel.LoadAsync(api, week, query.ToRequest(), Today(http), PlanWays.For(http), ct);
            return new RazorComponentResult<AddMealPanel>(new { Model = model with { CanAddPlaces = http.User.May(MisePolicies.Kitchen) }, Open = false });
        }).RequireAuthorization(MisePolicies.Plan);

        // The add panel's form (pick = r:/f:/l:/t: + id, repeated when several recipes or freezer meals are ticked: one
        // entry each, created in turn), and the legacy meal = r:/f: field that Cook's "Plan for tonight" and the day cards
        // still post. A refused add from the panel goes back to it with what was typed, less anything already added.
        app.MapPost("/plan/{week}/entries", async Task<IResult> (string week, [FromForm] AddEntryForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            // A number equal to what the box worked out to (its placeholder) keeps following who's eating: a stepper press
            // that landed back on it, or a phone still on an older panel.js, must not fix the servings.
            var servings = form.Servings;
            if (servings is not null && form.Kind is not null && !form.FreezerCook)
            {
                servings = (await AddMealModel.LoadAsync(api, week, AddRequest(form, null), Today(http), PlanWays.For(http), ct)).TypedServings(servings);
            }

            var template = new MealEntry
            {
                Date = form.Date ?? "",
                Slot = MealSlots.Parse(form.Slot) ?? MealSlot.Unspecified,
                Servings = servings ?? 0,
                ExtraToFreeze = form.ExtraToFreeze ?? 0,
                Note = (form.Note ?? "").Trim(),
                Status = form.Mode == "vote" ? MealEntryStatus.Candidate : MealEntryStatus.Planned,
            };
            template.EaterIds.AddRange(Eaters.ToSend(form.Eaters ?? [], form.EatersPosted ? form.EatersDefault ?? "" : null));
            // Only the first pick takes who's eating, servings and extra to freeze; the rest join the slot after it.
            var posted = form.Pick is { Length: > 0 } picks ? picks.AsEnumerable<string?>() : [form.Meal];
            // Several recipes and freezer meals ticked are one meal, served together, unless the form says they're separate (or they're
            // options to vote on). With a meal to go with, each is a dish of it.
            var together = form.Kind is not null && !form.Separate && form.Mode != "vote" && string.IsNullOrEmpty(form.With) && form.Pick is { Length: > 1 };
            if (together)
            {
                var courses = (await api.ListRecipesAsync(null, ct)).Recipes.ToDictionary(r => "r:" + r.Id, r => r.Course, StringComparer.Ordinal);
                posted = AddMealChoices.MainFirst([.. posted], courses);
            }

            var entries = AddMealChoices.Entries(posted, template);
            foreach (var dish in string.IsNullOrEmpty(form.With) ? [] : entries)
            {
                dish.WithEntryId = form.With;
                dish.Course = int.TryParse(form.Course, NumberStyles.None, CultureInfo.InvariantCulture, out var course) ? (Contracts.Recipes.V1.Course)course : Contracts.Recipes.V1.Course.Unspecified;
                dish.Status = MealEntryStatus.Planned;
            }

            foreach (var entry in entries.Where(e => e.Kind != MealKind.Recipe))
            {
                entry.ExtraToFreeze = 0; // only a recipe you cook can have extra to freeze
            }

            if (form.Kind is null)
            {
                return await PlanActionAsync(http, api, form.Date, async () =>
                {
                    foreach (var entry in entries) await api.CreateMealEntryAsync(entry, ct);
                }, ct);
            }

            Weeks.TryParse(form.Date, out var opened);
            var openedSlot = template.Slot;
            if (BulkDays.IsStep(form.Mode) && form.Date is not null)
            {
                // "2 nights", "Weekday lunches", "Next week ›": the sheet again with the days changed, nothing planned.
                var openedWeek = Weeks.StartOf(opened, PlanWays.For(http).WeekStarts);
                var ahead = PlanWays.For(http).WeeksAhead;
                var shown = BulkDays.Clamp(Weeks.TryParse(form.BulkWeek, out var w) ? w : openedWeek, openedWeek, ahead);
                var stepped = BulkDays.StepWeek(form.Mode, shown, openedWeek, ahead);
                var quick = BulkDays.Quick(form.Mode, opened, shown, Today(http));
                var days = quick is null ? (form.DaysPosted ? form.Days ?? [] : [BulkDays.Format(new BatchDay(opened, openedSlot))])
                    : [.. quick.Select(BulkDays.Format)];
                return await AddPanelAgainAsync(http, api, week, form with { Days = days, DaysPosted = true, BulkWeek = Weeks.ToText(stepped) }, null, ct);
            }

            if ((form.Pick is { Length: > 0 } ? form.Pick : form.Meal is { } dropped ? [dropped] : []).FirstOrDefault(p => p.StartsWith(AddMealChoices.SavedPrefix, StringComparison.Ordinal)) is { } savedPick)
            {
                // A saved meal: all its dishes in one go, on the one day ticked.
                var on = form.DaysPosted ? BulkDays.Parse(form.Days) : [new BatchDay(opened, openedSlot)];
                var savedError = form.Pick is { Length: > 1 } ? "Plan a saved meal by itself, then add other dishes to it."
                    : form.FreezerCook ? "Tick one recipe to cook for the freezer."
                    : form.Mode == "vote" ? "A saved meal is planned, not voted on."
                    : on.Count == 0 ? "Tick at least one day."
                    : on.Count > 1 ? "Plan a saved meal on one day at a time."
                    : form.EatersPosted && Eaters.NoneTicked(form.Eaters, form.EatersDefault) ? NobodyTicked
                    : null;
                if (savedError is null)
                {
                    var plan = new PlanSavedMealRequest
                    {
                        SavedMealId = savedPick[AddMealChoices.SavedPrefix.Length..], Date = Weeks.ToText(on[0].Date), Slot = on[0].Slot,
                        Servings = template.Servings, ExtraToFreeze = template.ExtraToFreeze,
                    };
                    plan.EaterIds.AddRange(template.EaterIds);
                    savedError = await TryAsync(() => api.PlanSavedMealAsync(plan, ct));
                }

                if (savedError is not null) return await AddPanelAgainAsync(http, api, week, form, savedError, ct);
                return IsHtmx(http)
                    ? await PlanBodyAsync(http, api, Weeks.ToText(opened), null, ct)
                    : Results.Redirect($"/mise/plan/{Weeks.ToText(Weeks.StartOf(opened, PlanWays.For(http).WeekStarts))}");
            }

            var bulk = form.DaysPosted ? BulkDays.Parse(form.Days) : [];
            var isBulk = form.DaysPosted && (bulk.Count != 1 || bulk[0] != new BatchDay(opened, openedSlot));
            if (form.FreezerCook)
            {
                // Just for the freezer: one recipe, planned (not voted on) on the opened day, eaten by nobody.
                var freezerError = entries.Count == 0 ? "Choose what to plan first."
                    : entries.Count > 1 || entries[0].Kind != MealKind.Recipe ? "Tick one recipe to cook for the freezer."
                    : form.Mode == "vote" ? "Cooking for the freezer is planned, not voted on."
                    : isBulk ? "Cook for the freezer on one day: untick the other days."
                    : null;
                if (freezerError is null)
                {
                    var cook = entries[0];
                    cook.FreezerCook = true;
                    cook.ExtraToFreeze = form.FreezerPortions ?? PlanWays.For(http).FreezerPortions;
                    cook.Servings = 0;
                    cook.EaterIds.Clear();
                    cook.Status = MealEntryStatus.Planned;
                    freezerError = await TryAsync(() => api.CreateMealEntryAsync(cook, ct));
                }

                if (freezerError is null)
                {
                    return IsHtmx(http)
                        ? await PlanBodyAsync(http, api, Weeks.ToText(opened), null, ct)
                        : Results.Redirect($"/mise/plan/{Weeks.ToText(Weeks.StartOf(opened, PlanWays.For(http).WeekStarts))}");
                }

                return await AddPanelAgainAsync(http, api, week, form, freezerError, ct);
            }

            if (isBulk)
            {
                var bulkError = entries.Count == 0 ? "Choose what to plan first."
                    : bulk.Count == 0 ? "Tick at least one day."
                    : entries.Count > 1 ? "To plan one meal on several days, tick just that one."
                    : entries[0].Kind is not (MealKind.Recipe or MealKind.Freezer) ? "Only a recipe or a freezer meal can go on several days."
                    : form.Mode == "vote" ? "Options to vote on go in one slot: untick the other days."
                    : form.EatersPosted && Eaters.NoneTicked(form.Eaters, form.EatersDefault) ? NobodyTicked
                    : null;
                if (bulkError is null)
                {
                    var request = new PlanMealAcrossDaysRequest
                    {
                        RecipeId = entries[0].Kind == MealKind.Recipe ? entries[0].RecipeId : "",
                        FreezerBatchId = entries[0].Kind == MealKind.Freezer ? entries[0].FreezerBatchId : "",
                        Cooking = form.Cooking switch { "once" => BatchCooking.CookOnce, "each" => BatchCooking.EachTime, _ => BatchCooking.Unspecified },
                        Servings = template.Servings,
                        ExtraToFreeze = entries[0].Kind == MealKind.Recipe ? template.ExtraToFreeze : 0,
                        Note = template.Note,
                    };
                    request.Days.AddRange(bulk.Select(b => new MealDay { Date = Weeks.ToText(b.Date), Slot = b.Slot }));
                    request.EaterIds.AddRange(template.EaterIds);
                    // Only for a recipe cooked once; without script the choice may still be there from before that was changed.
                    if (form.AheadOn is { Length: > 0 } ahead && bulk.Count > 1 && entries[0].Kind == MealKind.Recipe && form.Cooking != "each")
                        request.CookAhead = new CookAhead { Date = ahead, StartTime = form.AheadAt ?? "" };
                    bulkError = await TryAsync(() => api.PlanMealAcrossDaysAsync(request, ct));
                }

                if (bulkError is null)
                {
                    return IsHtmx(http)
                        ? await PlanBodyAsync(http, api, Weeks.ToText(opened), null, ct)
                        : Results.Redirect($"/mise/plan/{Weeks.ToText(Weeks.StartOf(opened, PlanWays.For(http).WeekStarts))}");
                }

                return await AddPanelAgainAsync(http, api, week, form, bulkError, ct);
            }

            var error = entries.Count == 0 ? "Choose what to plan first."
                : form.EatersPosted && Eaters.NoneTicked(form.Eaters, form.EatersDefault) ? NobodyTicked
                : null;
            var added = new List<string>();
            string? main = null;
            foreach (var entry in error is null ? entries : [])
            {
                error = await TryAsync(async () =>
                {
                    if (together && main is not null) entry.WithEntryId = main;
                    var created = await api.CreateMealEntryAsync(entry, ct);
                    main ??= created.Id;
                    added.Add(created.RecipeTitle is { Length: > 0 } title ? title : "the first"); // no title: it was added when this was sent before
                });
                if (error is null) continue;
                if (added.Count > 0) error = $"Added {string.Join(" and ", added)}. {entry.RecipeTitle}{(entry.RecipeTitle.Length > 0 ? ": " : "")}{error}";
                break;
            }

            // After a partial add the form's who's eating, servings and extra went with the first meal, which is planned.
            var rest = added.Count == 0 ? form : form.Rest(entries.Skip(added.Count), together ? main : form.With);
            if (error is null && Weeks.TryParse(form.Date, out var date))
            {
                return IsHtmx(http)
                    ? await PlanBodyAsync(http, api, Weeks.ToText(date), null, ct)
                    : Results.Redirect($"/mise/plan/{FirstOf(http, date)}");
            }

            return await AddPanelAgainAsync(http, api, week, rest, error ?? "Choose a day first.", ct);
        }).RequireAuthorization(MisePolicies.Plan);

        // Cooking once for two nights (ADR-0013): yes, no thanks, and putting it back.
        app.MapPost("/plan/cook-once", async ([FromForm] CookOnceForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PlanActionAsync(http, api, form.Date, () => api.AcceptCookOnceAsync(form.First ?? "", form.Later ?? "", form.Etag ?? "", ct), ct)).RequireAuthorization(MisePolicies.Plan);
        app.MapPost("/plan/cook-once/decline", async ([FromForm] CookOnceForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PlanActionAsync(http, api, form.Date, () => api.DeclineCookOnceAsync(form.First ?? "", form.Later ?? "", ct), ct)).RequireAuthorization(MisePolicies.Plan);
        app.MapPost("/plan/cook-once/undo", async ([FromForm] CookOnceForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PlanActionAsync(http, api, form.Date, () => api.UndoCookOnceAsync(form.Later ?? "", ct), ct)).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/plan/entries/{id}/delete", async (string id, [FromForm] DayForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (form.Also is { Length: > 0 } said)
            {
                // Its leftovers too, if they're the ones the person was shown.
                var now = await RemoveModel.LoadAsync(api, id, WeekOf(http, form.Date), ct);
                return now?.Said(said) == false ? AskToRemove(http, now with { Changed = true }, "More leftovers were planned from it since.")
                    : await PlanActionAsync(http, api, form.Date, () => api.DeleteMealEntryAsync(id, ct, withLeftovers: true), ct);
            }

            var error = await TryAsync(() => api.DeleteMealEntryAsync(id, ct));
            return error is not null && await RemoveModel.LoadAsync(api, id, WeekOf(http, form.Date), ct) is { Leftovers.Count: > 0 } model
                ? AskToRemove(http, model, error) : await PlanAnswerAsync(http, api, form.Date, error, ct);
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/plan/entries/{id}/choose", async (string id, [FromForm] DayForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Date, () => api.ChooseMealEntryAsync(id, ct), ct);
        }).RequireAuthorization(MisePolicies.Plan);

        // extra: what was really made for the freezer, when a cook finished offline says so (js/offline-cook.js).
        app.MapPost("/plan/entries/{id}/cook", async (string id, [FromForm] DayForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Date, () => api.CookMealEntryAsync(id, ct, form.Extra), ct);
        }).RequireAuthorization(MisePolicies.Freezer);

        // The morning prompt's "Yes, we did": last night's meal happened (any kind).
        app.MapPost("/plan/entries/{id}/had", async (string id, [FromForm] DayForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Date, () => api.CookMealEntryAsync(id, ct), ct);
        }).RequireAuthorization(MisePolicies.Freezer);

        // Didn't happen: the panel as a fragment (its GET form re-renders .panel-body from it), then the three actions.
        app.MapGet("/plan/entries/_didnt-happen", async Task<IResult> (string? id, string? week, string? what, string? to, HttpContext http, MiseApiClient api,
            CancellationToken ct) =>
        {
            var model = await DidntHappenModel.LoadAsync(api, id ?? "", week, what, to, Today(http), http.User.May(MisePolicies.Freezer), PlanWays.For(http), ct);
            return model is null ? Results.NotFound() : new RazorComponentResult<DidntHappenPanel>(new { Model = model, Open = false });
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapGet("/plan/entries/_move-to", async Task<IResult> (string? id, string? week, string? on, string? date, int? slot, HttpContext http,
            MiseApiClient api, CancellationToken ct) =>
        {
            var model = await MoveToModel.LoadAsync(api, id ?? "", week, on, date, slot, Today(http), ct);
            return model is null ? Results.NotFound() : new RazorComponentResult<MoveToPanel>(new { Model = model, Open = false });
        }).RequireAuthorization(MisePolicies.Plan);

        // Who's eating one meal: the panel as a fragment, then its form.
        app.MapGet("/plan/entries/_eaters", async Task<IResult> (string? id, string? week, string? from, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var model = await EatersModel.LoadAsync(api, id ?? "", week, Today(http), null, null, null, ct);
            return model is null ? Results.NotFound()
                : new RazorComponentResult<EatersPanel>(new { Model = model.From(from), Open = false });
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/plan/entries/{id}/eaters", async Task<IResult> (string id, [FromForm] EatersForm form, HttpContext http, MiseApiClient api,
            CancellationToken ct) =>
        {
            var ticked = form.Eaters ?? [];
            var fromShopping = form.From == "shopping" || ShopList.TryParse(form.From, out _);
            // As on the add sheet: the number the box worked out to (its placeholder) keeps following who's eating.
            var servings = form.Servings is null ? 0
                : (await EatersModel.LoadAsync(api, id, form.Week, Today(http), form.EatersPosted ? ticked : null, null, null, ct))?.TypedServings(form.Servings)
                  ?? form.Servings.Value;
            var error = form.EatersPosted && Eaters.NoneTicked(ticked, form.EatersDefault) ? NobodyTicked
                : await TryAsync(() => api.SetMealEntryEatersAsync(id, Eaters.ToSend(ticked, form.EatersPosted ? form.EatersDefault ?? "" : null),
                    servings, ct));
            if (error is null && fromShopping && ShopList.TryParse(form.From == "shopping" ? form.Week : form.From, out var of))
                return IsHtmx(http) ? await ShoppingListAsync(http, api, of, ct) : BackToList(http, of, null);

            if (error is null) return await PlanActionAsync(http, api, form.Week, () => Task.CompletedTask, ct);

            if (!IsHtmx(http)) return Results.Redirect($"{PlanLinks.Eaters(form.Week ?? "", id, fromShopping ? form.From : null)}&error={Uri.EscapeDataString(error)}");
            var model = await EatersModel.LoadAsync(api, id, form.Week, Today(http), ticked, form.Servings, error, ct);
            if (model is null) return await PlanBodyAsync(http, api, form.Week ?? "", NoLongerThere, ct);
            // Back into the panel, not the plan.
            http.Response.Headers["HX-Retarget"] = "#panel-host";
            http.Response.Headers["HX-Reswap"] = "innerHTML";
            return new RazorComponentResult<EatersPanel>(new { Model = model.From(form.From), Open = false });
        }).RequireAuthorization(MisePolicies.Plan);

        // Moves a meal (and its leftovers) to another day and slot; swap trades places with the meals planned there.
        app.MapPost("/plan/entries/{id}/move", async (string id, [FromForm] MoveForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var slot = MealSlots.Parse(form.Slot) ?? MealSlot.Unspecified;
            return await PlanActionAsync(http, api, form.Week ?? form.Date,
                () => api.MoveMealEntryAsync(id, form.Date ?? "", slot, form.Swap, (form.Reason ?? "").Trim(), ct), ct);
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/plan/entries/{id}/skip", async (string id, [FromForm] MoveForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            // Its leftovers go too if they're the ones the panel said. Otherwise it's refused, saying which days they are.
            var also = form.Also is { Length: > 0 } said && (await RemoveModel.LoadAsync(api, id, WeekOf(http, form.Date), ct))?.Said(said) == true;
            return await PlanActionAsync(http, api, form.Week ?? form.Date, () => api.SkipMealEntryAsync(id, (form.Reason ?? "").Trim(), ct, also), ct);
        }).RequireAuthorization(MisePolicies.Plan);

        // Cooked but not eaten: mark it had (unless it already is), then plan its leftovers on the chosen night.
        app.MapPost("/plan/entries/{id}/leftovers", async (string id, [FromForm] MoveForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Week ?? form.Date, async () =>
            {
                var leftovers = new MealEntry { Kind = MealKind.Leftovers, LeftoversOfEntryId = id, Date = form.Date ?? "", Slot = MealSlot.Dinner, Servings = form.Servings ?? 0 };
                if ((await api.ListMealEntriesAsync(id, ct)).FirstOrDefault(e => e.Id == id) is { Pizza: { } pizza, Cooked: false })
                {
                    // Nobody ate it that night, so every pizza not planned already is left over.
                    pizza.Tonight = 0;
                    pizza = (await api.SetMealEntryPizzaAsync(id, pizza, ct: ct)).Pizza;
                    if (form.Servings is null && pizza.Spare > 0) leftovers.LeftoverPizzas.Add(new LeftoverPizza { Count = pizza.Spare });
                }

                try
                {
                    await api.CookMealEntryAsync(id, ct);
                }
                catch (ApiValidationException)
                {
                    // Already marked had: the leftovers can still be planned.
                }

                await api.CreateMealEntryAsync(leftovers, ct);
            }, ct);
        }).RequireAuthorization(MisePolicies.Plan, MisePolicies.Freezer); // It marks the meal cooked as well.

        // "Plan the other 2" on a pizza meal: some of what's left, on a later day.
        app.MapPost("/plan/entries/{id}/pizza-later", async (string id, [FromForm] PizzaLaterForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PlanActionAsync(http, api, form.Date, async () =>
            {
                var meal = new MealEntry { Kind = MealKind.Leftovers, LeftoversOfEntryId = id, Date = form.On ?? "", Slot = MealSlots.Parse(form.Slot) ?? MealSlot.Dinner };
                if (form.Count is { } count) meal.LeftoverPizzas.Add(new LeftoverPizza { Name = form.Which ?? "", Count = count });
                await api.CreateMealEntryAsync(meal, ct);
            }, ct)).RequireAuthorization(MisePolicies.Plan);

        app.MapGet("/plan/{week}/_day/{date}",async Task<IResult> (string week, string date, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (!Weeks.TryParse(date, out var day)) return Results.NotFound();
            var plan = await PlanLoader.LoadAsync(api, date, Today(http), PlanMay.Of(http.User), PlanWays.For(http), null, ct, SignedIn.Name(http.User));
            return new RazorComponentResult<DayPanel>(new { Model = await DayPanelModel.LoadAsync(api, plan, day, ct), Open = false });
        });

        // The desktop shelf's search as you type (the plain form GETs /plan/{week}?q= instead).
        app.MapGet("/plan/{week}/_shelf", async (string week, string? q, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var today = Today(http);
            var start = Weeks.StartOf(Weeks.TryParse(week, out var w) ? w : today, PlanWays.For(http).WeekStarts);
            var freezer = await api.ListFreezerBatchesAsync(false, ct);
            var shelf = await PlanLoader.LoadShelfAsync(api, today, PlanWays.For(http), q, freezer, ct);
            return new RazorComponentResult<ShelfResults>(new { WeekStart = Weeks.ToText(start), Today = today, Shelf = shelf });
        }).RequireAuthorization(MisePolicies.Plan);

        // "Pick from these" on a planned recipe meal: the ticked lines (pick), all of them unticked counting; reset puts the
        // recipe's defaults back. Anyone in the household may (the API checks), so it needs only the fallback policy.
        app.MapPost("/plan/entries/{id}/picks", async (string id, [FromForm] PicksForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Date,
                () => api.SetMealEntryPicksAsync(id, form.Reset == "1" ? null : form.Pick ?? [], ct), ct);
        });

        // "Serve at" on a planned meal (HH:mm from <input type=time>); clear takes it away. Anyone in the household may (the
        // API checks), so it needs only the fallback policy.
        app.MapPost("/plan/entries/{id}/serve-time", async (string id, [FromForm] ServeTimeForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Date,
                () => api.SetMealEntryServeTimeAsync(id, form.Clear == "1" ? "" : form.Serve ?? "", ct), ct);
        });

        // "Cook ahead" on a planned meal (ADR-0019): the day and when to start; usual=1 cooks it on its own day after all.
        app.MapPost("/plan/entries/{id}/cook-ahead", async (string id, [FromForm] PartForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PlanActionAsync(http, api, form.Date, () => api.SetMealEntryCookAheadAsync(id, form.Usual == "1" ? "" : form.On ?? "", form.Usual == "1" ? "" : form.At ?? "", ct), ct))
            .RequireAuthorization(MisePolicies.Plan);

        // An early part of a meal over several days ("Make the dough"): when it's done, and that it is (or, with undo, isn't). Anyone in the
        // household may (the API checks), so these need only the fallback policy.
        app.MapPost("/plan/entries/{id}/parts/{number:int}/move", async (string id, int number, [FromForm] PartForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PlanActionAsync(http, api, form.Date, () => api.MoveMealPartAsync(id, number, form.Usual == "1" ? "" : form.On ?? "", form.At ?? "", ct), ct));
        app.MapPost("/plan/entries/{id}/parts/{number:int}/done", async (string id, int number, [FromForm] PartForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PlanActionAsync(http, api, form.Date, () => 
            {
                var at = CookEndpoints.Made(http);
                if (form.On is { Length: > 0 } || form.At is { Length: > 0 })
                {
                    if (!Weeks.TryParse(form.On, out var day) || !ServeTimes.TryParse(form.At ?? "", out var time) || time is not { } clock)
                        throw new ApiValidationException("Say which day it was done, and about when.", new Dictionary<string, string>());
                    at = ServeTimes.At(day, clock, http.RequestServices.GetRequiredService<IZones>().Home);
                }

                return api.SetMealPartDoneAsync(id, number, form.Undo != "1", at, ct);
            }, ct));

        // "Meat weight" on a planned roast (kg as typed: "2.9", "2,9", "2.9 kg"; doneness a Doneness name, e.g. "MediumRare");
        // clear takes both away. Anyone in the household may (the API checks), so it needs only the fallback policy.
        app.MapPost("/plan/entries/{id}/roast", async (string id, [FromForm] RoastWeightForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Date, () =>
            {
                if (form.Clear == "1") return api.SetMealEntryRoastAsync(id, 0, Doneness.Unspecified, ct);
                if (MealRoasts.ParseKg(form.Kg) is not { } grams)
                    throw new ApiValidationException(MealRoasts.WeightProblem, new Dictionary<string, string> { ["weight_grams"] = MealRoasts.WeightProblem });
                var doneness = Enum.TryParse<Doneness>(form.Doneness, ignoreCase: true, out var d) && Enum.IsDefined(d) ? d : Doneness.Unspecified;
                return api.SetMealEntryRoastAsync(id, grams, doneness, ct);
            }, ct);
        });

        // "Who's cooking" on a planned meal (cook: person ids ticked); clear says nobody yet. Anyone in the household may (the
        // API checks), so it needs only the fallback policy.
        app.MapPost("/plan/entries/{id}/cooks", async (string id, [FromForm] CooksForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Date,
                () => api.SetMealEntryCooksAsync(id, form.Clear == "1" ? [] : form.Cook ?? [], ct), ct);
        });

        app.MapPost("/plan/entries/{id}/vote", async (string id, [FromForm] DayForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await PlanActionAsync(http, api, form.Date, () => api.VoteForMealEntryAsync(id, ct), ct);
        });

        app.MapPost("/freezer", async ([FromForm] FreezerForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await FreezerActionAsync(http, api, () => api.CreateFreezerBatchAsync(new FreezerBatch
            {
                Name = form.Name ?? "",
                RecipeId = form.RecipeId ?? "",
                Portions = PlanView.TotalPortions(form.Containers ?? 1, form.Portions ?? 0),
                PortionsPerContainer = form.Portions ?? 0,
                Part = form.Part ?? "",
                FinishRecipeId = form.FinishRecipeId ?? "",
                FrozenOn = form.FrozenOn ?? "",
                Note = form.Note ?? "",
            }, ct), ct)).RequireAuthorization(MisePolicies.Freezer);

        // Correcting a batch: here Portions is the total left, since a container may have been started.
        app.MapPost("/freezer/{id}", async (string id, [FromForm] FreezerForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await FreezerActionAsync(http, api, async () =>
            {
                var batch = (await api.ListFreezerBatchesAsync(true, ct)).FirstOrDefault(b => b.Id == id)
                    ?? throw new ApiNotFoundException();
                batch.Name = form.Name ?? "";
                batch.Portions = form.Portions ?? batch.Portions;
                batch.PortionsPerContainer = form.PerContainer ?? 0;
                batch.Part = form.Part ?? "";
                // Not sent (an older page) keeps it; "" clears it.
                if (form.FinishRecipeId is { } finish) batch.FinishRecipeId = finish;
                batch.Note = form.Note ?? "";
                await api.UpdateFreezerBatchAsync(batch, ct);
            }, ct);
        }).RequireAuthorization(MisePolicies.Freezer);

        // The finishing recipe, from /freezer/{id}/finish: "" takes it off. A refused one goes back to the page with why.
        app.MapPost("/freezer/{id}/finish", async (string id, [FromForm] FreezerForm form, MiseApiClient api, CancellationToken ct) =>
        {
            var error = await TryAsync(async () =>
            {
                var batch = (await api.ListFreezerBatchesAsync(true, ct)).FirstOrDefault(b => b.Id == id)
                    ?? throw new ApiNotFoundException();
                batch.FinishRecipeId = form.FinishRecipeId ?? "";
                await api.UpdateFreezerBatchAsync(batch, ct);
            });
            return Results.Redirect(error is null ? "/mise/freezer" : $"/mise/freezer/{Uri.EscapeDataString(id)}/finish{ErrorQuery(error)}");
        }).RequireAuthorization(MisePolicies.Freezer);

        app.MapPost("/freezer/{id}/adjust", async (string id, [FromForm] AdjustForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await FreezerActionAsync(http, api, async () =>
            {
                var batch = (await api.ListFreezerBatchesAsync(true, ct)).FirstOrDefault(b => b.Id == id)
                    ?? throw new ApiNotFoundException();
                batch.Portions = Math.Clamp(batch.Portions + Math.Clamp(form.Delta, -100, 100), 0, 100);
                await api.UpdateFreezerBatchAsync(batch, ct);
            }, ct);
        }).RequireAuthorization(MisePolicies.Freezer);

        app.MapPost("/freezer/{id}/delete", async (string id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            return await FreezerActionAsync(http, api, () => api.DeleteFreezerBatchAsync(id, ct), ct);
        }).RequireAuthorization(MisePolicies.Freezer).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());

        app.MapTakeawayEndpoints();
        app.MapSavedMealEndpoints();
        app.MapPeopleEndpoints();
        app.MapWhosHomeEndpoints();

        app.MapPost("/pantry", async ([FromForm] PantryForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PantryActionAsync(http, api, () => api.CreatePantryItemAsync(new PantryItem
            {
                Name = form.Name ?? "",
                Location = form.Location is >= 1 and <= 4 ? (PantryLocation)form.Location : PantryLocation.Pantry,
                Note = form.Note ?? "",
                InSeason = form.InSeason,
            }, ct), ct));

        app.MapPost("/pantry/{id}/season", async (string id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PantryActionAsync(http, api, async () =>
            {
                var item = (await api.ListPantryItemsAsync(ct)).FirstOrDefault(i => i.Id == id);
                if (item is null) return;
                item.InSeason = !item.InSeason;
                await api.UpdatePantryItemAsync(item, ct);
            }, ct)).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());

        app.MapPost("/pantry/{id}/delete", async (string id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PantryActionAsync(http, api, () => api.DeletePantryItemAsync(id, ct), ct)).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());

        // "Find on Coles": off to their search, remembering what it's for; then what they picked comes back to the form, shared
        // from a phone or sent by the bookmark. Both are GETs another site could open, so neither saves anything.
        app.MapGet("/products/find", (string? ingredient, string? recipe, string? week, HttpContext http, TimeProvider clock, IOptionsSnapshot<ColesOptions> coles) =>
        {
            if (!coles.Value.Enabled || string.IsNullOrWhiteSpace(ingredient) || ingredient.Length > 200) return Results.Redirect("/mise/products");
            new FindingProduct(ingredient.Trim(), recipe, week).Remember(http.Response, clock.GetUtcNow());
            return Results.Redirect(ProductText.ColesSearch(ingredient.Trim()));
        }).RequireAuthorization(MisePolicies.Shopping);

        app.MapGet("/products/shared", (string? url, string? text, string? title, HttpContext http) =>
            Results.Redirect(FindingProduct.FromRequest(http.Request).Shared(url, text, title))).RequireAuthorization(MisePolicies.Shopping);

        // Product links: a save goes back to where it was opened from, or stays on the form to ask for a pack size the
        // address doesn't give; a refused one keeps what was typed.
        app.MapPost("/products/save", async ([FromForm] ProductForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var creating = string.IsNullOrEmpty(form.Id);
            var link = new ProductLink
            {
                Id = form.Id ?? "",
                Ingredient = form.Ingredient ?? "",
                RecipeId = creating && form.OnlyRecipe ? form.Recipe ?? "" : "",
                Url = form.Url ?? "",
                Name = form.Name ?? "",
                PackQuantity = form.PackQuantity ?? 0,
                PackUnit = form.PackQuantity > 0 ? form.PackUnit ?? "" : "",
                Usual = form.Usual,
            };
            var error = await TryAsync(async () => link = creating ? await api.CreateProductLinkAsync(link, ct) : await api.UpdateProductLinkAsync(link, ct));
            if (error is null)
            {
                http.Response.Cookies.Delete(FindingProduct.CookieName); // found it
                if (creating && link.PackQuantity <= 0 && !form.Same) return Results.Redirect(With(ProductText.Edit(link.Id, form.Recipe, form.Week), "ask=true"));
                var back = ProductText.Back(form.Recipe, form.Week);
                return Results.Redirect(back == "/mise/products" ? $"/mise/products?done={Uri.EscapeDataString(link.Id)}{(creating && form.Same ? "&undo=true" : "")}" : back);
            }

            var pack = form.PackQuantity?.ToString(CultureInfo.InvariantCulture) ?? "";
            var typed = $"url={Uri.EscapeDataString(link.Url)}&name={Uri.EscapeDataString(link.Name)}&pack={pack}&unit={Uri.EscapeDataString(form.PackUnit ?? "")}"
                + (creating ? "" : $"&usual={(form.Usual ? "true" : "false")}") + $"&error={Uri.EscapeDataString(error)}";
            return Results.Redirect(creating
                ? With(ProductText.New(link.Ingredient, form.Recipe, form.Week), typed + (form.OnlyRecipe ? "&everywhere=false" : "&everywhere=true"))
                : With(ProductText.Edit(link.Id, form.Recipe, form.Week), typed));

            static string With(string path, string query) => path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + query;
        }).RequireAuthorization(MisePolicies.Shopping);

        // "Not the same" (and Undo) on a suggestion: the ingredient's row again, without it.
        app.MapPost("/products/not-same", async Task<IResult> ([FromForm] NotSameForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var name = form.Ingredient ?? "";
            var error = await TryAsync(() => api.SetProductNotSameAsync(name, form.Link ?? "", form.NotSame, ct));
            var week = Weeks.TryParse(form.Week, out var date) ? FirstOf(http, date) : null;
            if (!IsHtmx(http) || error is not null)
            {
                var page = week is null ? "/mise/products?view=needs" : $"/mise/products?week={week}";
                if (IsHtmx(http)) http.Response.Headers["HX-Redirect"] = page + "&error=" + Uri.EscapeDataString(error!);
                return IsHtmx(http) ? Results.NoContent() : Results.Redirect(error is null ? page : page + "&error=" + Uri.EscapeDataString(error));
            }

            var links = await api.ListProductLinksAsync(ct);
            var item = (await api.GetProductCoverageAsync(ct)).Unlinked.FirstOrDefault(u => u.Names.Contains(name, StringComparer.OrdinalIgnoreCase));
            return new RazorComponentResult<UnlinkedRow>(new { Name = name, Item = item, Similar = ProductText.Similar(item, links), Week = week, Refused = form.NotSame ? links.FirstOrDefault(l => l.Id == form.Link) : null });
        }).RequireAuthorization(MisePolicies.Shopping);

        app.MapPost("/products/{id}/delete", async (string id, [FromForm] ProductForm form, MiseApiClient api, CancellationToken ct) =>
        {
            await api.DeleteProductLinkAsync(id, ct);
            return Results.Redirect(ProductText.Back(form.Recipe, form.Week));
        }).RequireAuthorization(MisePolicies.Shopping);

        app.MapPost("/roasts/{id}/delete", async (string id, MiseApiClient api, CancellationToken ct) =>
        {
            await api.DeleteRoastProfileAsync(id, ct);
            return Results.Redirect("/mise/roasts");
        }).RequireAuthorization(MisePolicies.Kitchen).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());

        // The day weeks start on, once what it would do has been looked at (WeekStart.razor).
        app.MapPost("/week", async ([FromForm] string? starts, [FromForm] int? number, [FromForm] string[]? begun, MiseApiClient api, CancellationToken ct) =>
            await TryAsync(() => api.ChangeWeekStartAsync(starts ?? "", number ?? -1, begun ?? [], ct)) is { } error
                ? Results.Redirect($"/mise/week?starts={Uri.EscapeDataString(starts ?? "")}&error={Uri.EscapeDataString(error)}")
                : Results.Redirect("/mise/week?done=true")).RequireAuthorization(MisePolicies.Adult, MisePolicies.Plan);

        app.MapPost("/shopping/{week}/check", async Task<IResult> (string week, [FromForm] CheckForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
            var error = await TryAsync(() => api.CheckShoppingAsync(of, [form.Key ?? "", .. form.Keys ?? []], form.Checked, form.Seen, MadeOffline(http), ct));
            if (!IsHtmx(http)) return BackToList(http, of, error);
            return await ShoppingListAsync(http, api, of, ct, error);
        });

        // "All items" / "By meal" under htmx: the list in the view asked for (the switch's hx-select takes #shopping-items),
        // remembered in a cookie. Without JS the page reads ?view= itself.
        app.MapGet("/shopping/{week}/_items", async Task<IResult> (string week, string[]? view, HttpContext http, MiseApiClient api, TimeProvider clock,
            CancellationToken ct) =>
        {
            if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
            // htmx may send the pressed button's view=… as well as the URL's: the first is enough.
            var asked = ShoppingByMeal.Parse(view?.FirstOrDefault());
            if (asked is { } chosen) RememberShoppingView(http, chosen, clock);
            return await ShoppingListAsync(http, api, of, ct, view: asked);
        });

        // "Remember it's in the pantry": a staple we have goes on the pantry list (any member may), so next time it's on hand.
        app.MapPost("/shopping/{week}/remember", async Task<IResult> (string week, [FromForm] CheckForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
            var item = (await api.GetShoppingListAsync(of, ct)).Items.FirstOrDefault(i => i.Key == form.Key);
            var error = item is null ? "That isn't on this list any more."
                : await TryAsync(() => api.CreatePantryItemAsync(new PantryItem { Name = item.Name, Location = PantryLocation.Pantry }, ct));
            if (!IsHtmx(http)) return BackToList(http, of, error);
            return await ShoppingListAsync(http, api, of, ct, error);
        });

        // "Done shopping" (shopped=true) and "Not done yet" (false): parents mark the week's list as bought.
        app.MapPost("/shopping/{week}/shopped", async Task<IResult> (string week, [FromForm] ShoppedForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
            var error = await TryAsync(() => form.Shopped ? api.FinishShoppingAsync(of, form.Only, ct) : api.SetShoppingListShoppedAsync(of.Text, false, ct));
            if (!IsHtmx(http)) return BackToList(http, of, error);
            return await ShoppingListAsync(http, api, of, ct, error);
        }).RequireAuthorization(MisePolicies.Shopping);

        // "Start again": untick everything, or a fresh shop; and putting back what was there.
        app.MapPost("/shopping/{week}/again", async Task<IResult> (string week, [FromForm] string? kind, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
            var error = await TryAsync(() => api.StartShoppingAgainAsync(of, kind == "fresh" ? ShoppingStartKind.Fresh : kind == "untick" ? ShoppingStartKind.Unticked : ShoppingStartKind.Unspecified, ct));
            return IsHtmx(http) ? await ShoppingListAsync(http, api, of, ct, error) : BackToList(http, of, error);
        }).RequireAuthorization(MisePolicies.Shopping);

        app.MapPost("/shopping/{week}/undo", async Task<IResult> (string week, [FromForm] int? number, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
            var error = await TryAsync(() => api.UndoStartShoppingAgainAsync(number ?? 0, ct));
            return IsHtmx(http) ? await ShoppingListAsync(http, api, of, ct, error) : BackToList(http, of, error);
        }).RequireAuthorization(MisePolicies.Shopping);

        // "Send to Coles" opens in a tab of its own: a page that goes on to coles.com.au, which adds the products to the trolley there. Nothing
        // (more) to send comes back to the list, saying so.
        app.MapPost("/shopping/{week}/coles", async Task<IResult> (string week, [FromForm] bool? again, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
            var url = "";
            var error = await TryAsync(async () => url = await api.SendToColesAsync(of, again ?? false, ct));
            return error is null ? OnToColes(url) : BackToList(http, of, error);
        }).RequireAuthorization(MisePolicies.Shopping);

        // A meal's servings from the shopping page ("Adjust serves…"): typed, so they no longer follow who's eating, unless
        // they're what who's eating works out to anyway (then it keeps following). Reset goes back to following.
        app.MapPost("/shopping/{week}/meals/{id}/servings", (string week, string id, [FromForm] ServingsForm form, HttpContext http, MiseApiClient api,
                CancellationToken ct) =>
            ShoppingMealAsync(http, api, week, id, entry => ShoppingServings.Typed(entry, form.Servings), ct))
            .RequireAuthorization(MisePolicies.Plan);

        // "Weight on the pack": what a roast's meat weighs, from whoever is at the shop (the API checks who may), so that its times can be worked out. Nothing on the
        // list changes. Kept on a phone with no signal, it's for the meal and not for the days the list was for; emptied, it's taken away again.
        app.MapPost("/shopping/meals/{id}/weight", async Task<IResult> (string id, [FromForm] PackWeightForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            if (!ShopList.TryParse(form.List ?? "", out var of)) return Results.NotFound();
            var grams = string.IsNullOrWhiteSpace(form.Kg) ? 0 : MealRoasts.ParseKg(form.Kg);
            var error = grams is { } weight ? await TryAsync(() => api.SetMealEntryRoastAsync(id, weight, Doneness.Unspecified, ct, weightOnly: true)) : MealRoasts.WeightProblem;
            if (!IsHtmx(http)) return BackToList(http, of, error);
            return await ShoppingListAsync(http, api, of, ct, error);
        });

        // "Extra for the freezer": a step (delta) from the dish's extra to freeze; a freezer cook keeps at least 1.
        app.MapPost("/shopping/{week}/meals/{id}/freeze", async Task<IResult> (string week, string id, [FromForm] AdjustForm form, HttpContext http,
            MiseApiClient api, CancellationToken ct) =>
        {
            if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
            // The stepper is the dish's, so the step may land on another of its days (id is any of its meals).
            var dish = ShoppingDish.From((await api.GetShoppingListAsync(of, ct)).Meals).FirstOrDefault(d => d.EntryIds.Contains(id));
            var error = dish is null || dish.ToCook.Count == 0 ? "That meal isn't on this list any more."
                : dish.FreezeTarget(form.Delta) is not { } meal ? null
                : await TryAsync(() => api.SetMealEntryExtraToFreezeAsync(meal.Id, ShoppingServings.Freezer(meal, form.Delta), ct));
            if (!IsHtmx(http)) return BackToList(http, of, error);
            return await ShoppingListAsync(http, api, of, ct, error);
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/shopping/{week}/meals/{id}/reset", (string week, string id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
                ShoppingMealAsync(http, api, week, id, _ => 0, ct))
            .RequireAuthorization(MisePolicies.Plan).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());
    }

    /// <summary>Saved meals: plain page forms. "Add this dish" and a refused save go back to the form with what's typed in the address.</summary>
    private static void MapSavedMealEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/meals/save", async Task<IResult> ([FromForm] SavedMealPost form, MiseApiClient api, CancellationToken ct) =>
        {
            var meal = SavedMealForm.Read(form.Id, form.Name, form.Dish, form.Course, form.Remove, form.AddRecipe, form.AddNote, form.AddCourse);
            meal.Revision = form.Revision ?? "";
            IReadOnlyDictionary<string, string> fields = new Dictionary<string, string>();
            string? error = null;
            if (form.Mode != "add")
            {
                try
                {
                    if (meal.Id.Length == 0) await api.CreateSavedMealAsync(meal, ct);
                    else await api.UpdateSavedMealAsync(meal, ct);
                    return Results.Redirect("/mise/meals");
                }
                catch (ApiValidationException e)
                {
                    fields = e.Fields;
                    if (!fields.Keys.Any(k => k is "name" or "dishes")) error = fields.GetValueOrDefault("revision") ?? e.Message;
                }
                catch (ApiNotFoundException)
                {
                    return Results.Redirect("/mise/meals" + ErrorQuery(NoLongerThere));
                }
            }

            var query = new List<string> { "name=" + Uri.EscapeDataString(meal.Name) };
            // Refused for being changed meanwhile, it opens as what's there now, to look at and change again.
            if (fields.ContainsKey("revision")) return Results.Redirect($"/mise/meals/{Uri.EscapeDataString(meal.Id)}/edit?error={Uri.EscapeDataString(error!)}");
            if (meal.Revision.Length > 0) query.Add("revision=" + Uri.EscapeDataString(meal.Revision));
            query.AddRange(meal.Dishes.Select(d => "d=" + Uri.EscapeDataString(SavedMealForm.ToQuery(d))));
            if (fields.GetValueOrDefault("name") is { } nameError) query.Add("nameError=" + Uri.EscapeDataString(nameError));
            if (fields.GetValueOrDefault("dishes") is { } dishesError) query.Add("dishesError=" + Uri.EscapeDataString(dishesError));
            if (error is not null) query.Add("error=" + Uri.EscapeDataString(error));
            return Results.Redirect((meal.Id.Length == 0 ? "/mise/meals/new" : $"/mise/meals/{Uri.EscapeDataString(meal.Id)}/edit") + "?" + string.Join('&', query));
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/meals/starters", async Task<IResult> ([FromForm] string[]? starter, [FromForm] bool? setup, MiseApiClient api, CancellationToken ct) =>
        {
            if (starter is not { Length: > 0 }) return Results.Redirect("/mise/meals/starters" + (setup == true ? "?setup=true" : ""));
            var error = await TryAsync(() => api.AddStarterMealsAsync(starter, ct));
            return Results.Redirect((setup == true ? KitchenSetup.Page : "/mise/meals") + (error is null ? "" : ErrorQuery(error)));
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/meals/join", async Task<IResult> ([FromForm] string[]? id, [FromForm] string? name, MiseApiClient api, CancellationToken ct) =>
        {
            var error = await TryAsync(() => api.JoinSavedMealsAsync(id ?? [], name ?? "", preview: false, ct));
            return Results.Redirect(error is null ? "/mise/meals" : $"/mise/meals/join{ErrorQuery(error)}&{string.Join('&', (id ?? []).Select(i => "id=" + Uri.EscapeDataString(i)))}");
        }).RequireAuthorization(MisePolicies.Plan);

        // From a recipe's page: it goes in as a choice for a part of a meal.
        app.MapPost("/recipes/{id}/part-of", async Task<IResult> (string id, [FromForm] string? meal, MiseApiClient api, CancellationToken ct) =>
        {
            if (await api.GetRecipeAsync(id, ct) is not { } recipe) return Results.NotFound();
            string? error = "That meal has changed. Add it there.";
            if (PartOfMeals.Likely(await api.ListSavedMealsAsync(ct), recipe, 50).FirstOrDefault(o => o.Meal.Id == meal) is { } offer)
                error = await TryAsync(() => api.AddSavedMealChoiceAsync(new AddSavedMealChoiceRequest { Id = offer.Meal.Id, Kind = offer.Part.Kind, Word = offer.Part.Word, Choice = PartOfMeals.Choice(offer, recipe) }, ct));
            return Results.Redirect($"/mise/recipes/{Uri.EscapeDataString(id)}{(error is null ? "" : ErrorQuery(error))}#part-of");
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/meals/{id}/delete", async (string id, MiseApiClient api, CancellationToken ct) =>
        {
            await api.DeleteSavedMealAsync(id, ct);
            return Results.Redirect("/mise/meals");
        }).RequireAuthorization(MisePolicies.Plan).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());

        // Saved pizzas were a page of their own, and are their meal's now. Where there's no meal for them, the meals page offers one.
        foreach (var old in new[] { "/pizzas", "/pizzas/new", "/pizzas/{id}/edit" })
        {
            app.MapGet(old, async (string? id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            {
                var meals = http.User.May(MisePolicies.Plan) ? await api.ListSavedMealsAsync(ct) : [];
                if (KindText.PizzaMeal(meals) is not { } meal) return Results.Redirect("/mise/meals");
                return Results.Redirect(old.EndsWith("/new", StringComparison.Ordinal) ? KindText.NewUrl(meal) : id is not null && meal.Kinds.Any(k => k.Id == id) ? KindText.EditUrl(meal, id) : KindText.Url(meal));
            });
        }

        app.MapPost("/meals/{meal}/kinds/starters", async (string meal, [FromForm] string[]? starter, MiseApiClient api, CancellationToken ct) =>
        {
            var error = starter is not { Length: > 0 } ? "Tick the ones you want first." : await TryAsync(() => api.AddStarterPizzasAsync(starter, ct));
            return Results.Redirect($"/mise/meals/{Uri.EscapeDataString(meal)}/parts{(error is null ? "" : ErrorQuery(error))}#kinds");
        }).RequireAuthorization(MisePolicies.Plan);

        app.MapPost("/meals/{meal}/kinds/{id}/delete", async (string meal, string id, MiseApiClient api, CancellationToken ct) =>
        {
            await api.DeleteSavedPizzaAsync(id, ct);
            return Results.Redirect($"/mise/meals/{Uri.EscapeDataString(meal)}/parts#kinds");
        }).RequireAuthorization(MisePolicies.Plan).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());
    }

    /// <summary>
    /// Takeaway places. The add/edit panel is a page without JS (/takeaway/new, /takeaway/{id}/edit) and a fragment
    /// under htmx (/takeaway/_edit), opened by panel.js. A save or delete redirects to /takeaway, or under htmx returns
    /// the #places list, which closes the panel. A refused save goes back to the form with the typed values and errors.
    /// </summary>
    private static void MapTakeawayEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/takeaway/_edit", async Task<IResult> (string? id, MiseApiClient api, CancellationToken ct) =>
        {
            var place = string.IsNullOrEmpty(id) ? new TakeawayPlace() : (await api.ListTakeawayPlacesAsync(ct)).FirstOrDefault(p => p.Id == id);
            if (place is null) return Results.NotFound();
            return new RazorComponentResult<TakeawayPlaceForm>(new { Place = place });
        }).RequireAuthorization(MisePolicies.Kitchen);

        app.MapPost("/takeaway/save", async Task<IResult> ([FromForm] TakeawayForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var place = new TakeawayPlace
            {
                Id = form.Id ?? "",
                Name = (form.Name ?? "").Trim(),
                MenuUrl = (form.MenuUrl ?? "").Trim(),
                Note = (form.Note ?? "").Trim(),
            };
            IReadOnlyDictionary<string, string> fields = new Dictionary<string, string>();
            string? error = null;
            try
            {
                if (place.Id.Length == 0) await api.CreateTakeawayPlaceAsync(place, ct);
                else await api.UpdateTakeawayPlaceAsync(place, ct);
            }
            catch (ApiValidationException e)
            {
                fields = e.Fields;
                if (!fields.Keys.Any(k => k is "name" or "menu_url" or "note")) error = e.Fields.Count > 0 ? string.Join(" ", e.Fields.Values) : e.Message;
            }
            catch (ApiNotFoundException)
            {
                return await TakeawayListAsync(http, api, "That's no longer there: someone else may have changed it.", ct);
            }

            if (fields.Count == 0 && error is null) return await TakeawayListAsync(http, api, null, ct);
            if (IsHtmx(http))
            {
                http.Response.Headers["HX-Retarget"] = "#panel-host";
                http.Response.Headers["HX-Reswap"] = "innerHTML";
                return new RazorComponentResult<TakeawayPlaceForm>(new { Place = place, Errors = fields, Error = error });
            }

            var query = new List<string>();
            void Add(string key, string? value)
            {
                if (!string.IsNullOrEmpty(value)) query.Add(key + "=" + Uri.EscapeDataString(value.Length > 500 ? value[..500] : value));
            }

            Add("name", place.Name);
            Add("menuUrl", place.MenuUrl);
            Add("note", place.Note);
            Add("nameError", fields.GetValueOrDefault("name"));
            Add("menuUrlError", fields.GetValueOrDefault("menu_url"));
            Add("noteError", fields.GetValueOrDefault("note"));
            Add("error", error);
            var page = place.Id.Length == 0 ? "/mise/takeaway/new" : $"/mise/takeaway/{Uri.EscapeDataString(place.Id)}/edit";
            return Results.Redirect(page + "?" + string.Join('&', query));
        }).RequireAuthorization(MisePolicies.Kitchen);

        app.MapPost("/takeaway/{id}/delete", async (string id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            await api.DeleteTakeawayPlaceAsync(id, ct);
            return await TakeawayListAsync(http, api, null, ct);
        }).RequireAuthorization(MisePolicies.Kitchen).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());
    }

    /// <summary>
    /// People. The add/edit panel is a page without JS (/people/new, /people/{id}/edit) and a fragment under htmx
    /// (/people/_edit), as the takeaway places do. Save, remove and merge go back to /people (under htmx: the #people
    /// list, which closes the panel); unlink and link go back to the person's panel. A refusal comes back in the panel.
    /// All parent-only; the API re-checks.
    /// </summary>
    private static void MapPeopleEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/people/_edit", async Task<IResult> (string? id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var people = await api.ListPeopleAsync(ct);
            var person = string.IsNullOrEmpty(id) ? new Person() : people.FirstOrDefault(p => p.Id == id);
            if (person is null) return Results.NotFound();
            return new RazorComponentResult<PersonEditPanel>(new { Person = person, People = people, CanManage = http.User.IsAdult() });
        }).RequireAuthorization(MisePolicies.Kitchen);

        app.MapPost("/people/save", async Task<IResult> ([FromForm] PersonSaveForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var person = new Person { Id = form.Id ?? "" };
            PersonFormValues.Apply(person, form.Name ?? "", form.Role ?? "", form.Portion ?? "", form.Age ?? "", form.Allergies ?? "", form.Dislikes ?? "");
            if (form.AllergiesAsked) person.AllergiesSaid = form.AllergiesNone;
            var toSave = person.Clone();
            if (toSave.Portion == 0 && toSave.Role != HouseholdRole.Unspecified)
            {
                toSave.Portion = (double)PeopleRules.DefaultPortion(toSave.Role, http.RequestServices.GetRequiredService<ISettings>());
            }

            IReadOnlyDictionary<string, string> fields = new Dictionary<string, string>();
            string? error = null;
            try
            {
                if (toSave.Id.Length == 0) await api.CreatePersonAsync(toSave, ct);
                else await api.UpdatePersonAsync(toSave, ct);
            }
            catch (ApiValidationException e)
            {
                fields = e.Fields;
                if (!fields.Keys.Any(k => PersonFields.Contains(k))) error = e.Fields.Count > 0 ? string.Join(" ", e.Fields.Values) : e.Message;
            }
            catch (ApiNotFoundException)
            {
                return await PeopleListAsync(http, api, NoLongerThere, ct);
            }

            if (fields.Count == 0 && error is null) return await PeopleListAsync(http, api, null, ct);
            if (IsHtmx(http))
            {
                var people = await api.ListPeopleAsync(ct);
                var saved = people.FirstOrDefault(p => p.Id == person.Id);
                CopyOutputs(saved, person);
                http.Response.Headers["HX-Retarget"] = "#panel-host";
                http.Response.Headers["HX-Reswap"] = "innerHTML";
                return new RazorComponentResult<PersonEditPanel>(new { Person = person, Saved = saved, People = people, Errors = fields, Error = error, CanManage = http.User.IsAdult() });
            }

            var query = new List<string>();
            void Add(string key, string? value)
            {
                if (!string.IsNullOrEmpty(value)) query.Add(key + "=" + Uri.EscapeDataString(value.Length > 500 ? value[..500] : value));
            }

            Add("name", person.Name);
            Add("role", person.Role == HouseholdRole.Unspecified ? null : ((int)person.Role).ToString(CultureInfo.InvariantCulture));
            Add("portion", person.Portion == 0 ? null : person.Portion.ToString(CultureInfo.InvariantCulture));
            Add("age", form.Age?.Trim());
            Add("allergies", string.Join(", ", person.Allergies));
            Add("dislikes", string.Join(", ", person.Dislikes));
            foreach (var field in PersonFields) Add(field + "Error", fields.GetValueOrDefault(field));
            Add("error", error);
            var page = person.Id.Length == 0 ? "/mise/people/new" : $"/mise/people/{Uri.EscapeDataString(person.Id)}/edit";
            return Results.Redirect(page + "?" + string.Join('&', query));
        }).RequireAuthorization(MisePolicies.Kitchen);

        app.MapPost("/people/{id}/delete", async (string id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var error = await TryAsync(() => api.DeletePersonAsync(id, ct));
            return error is null ? await PeopleListAsync(http, api, null, ct) : await PersonPanelAsync(http, api, id, error, ct);
        }).RequireAuthorization(MisePolicies.Adult).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());

        app.MapPost("/people/{id}/unlink", async (string id, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await PersonPanelAsync(http, api, id, await TryAsync(() => api.UnlinkPersonAsync(id, ct)), ct))
            .RequireAuthorization(MisePolicies.Adult).WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute());

        app.MapPost("/people/{id}/link", async (string id, [FromForm] LinkForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var error = string.IsNullOrEmpty(form.From)
                ? "Choose who to move the sign-in from."
                : await TryAsync(() => api.LinkPersonAsync(id, form.From, ct));
            return await PersonPanelAsync(http, api, id, error, ct);
        }).RequireAuthorization(MisePolicies.Adult);

        // "Merge into…": the person whose panel this is ({id}) is removed and folded into Other, which is kept.
        app.MapPost("/people/{id}/merge", async (string id, [FromForm] MergeForm form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var error = form.Confirm != "yes" ? "Tick the box to confirm the merge."
                : string.IsNullOrEmpty(form.Other) ? "Choose who to merge them into."
                : await TryAsync(() => api.MergePeopleAsync(form.Other, id, ct));
            return error is null ? await PeopleListAsync(http, api, null, ct) : await PersonPanelAsync(http, api, id, error, ct);
        }).RequireAuthorization(MisePolicies.Adult);
    }

    private const string NobodyTicked = "Tick who's eating.";

    private const string NoLongerThere = "That's no longer there: someone else may have changed it.";

    /// <summary>The proto fields the person form shows messages under.</summary>
    /// <summary>Who's home: the mark-out sheet and the day sheet's toggles. Any member; the API refuses a child changing someone else.</summary>
    private static void MapWhosHomeEndpoints(this IEndpointRouteBuilder app)
    {
        // The sheet as a fragment, opened from the day sheet or the board, and re-rendered from the form as switches flip.
        app.MapGet("/plan/{week}/_out", async Task<IResult> (string week, [AsParameters] MarkOutQuery query, HttpContext http, MiseApiClient api,
            CancellationToken ct) =>
        {
            if (!Weeks.TryParse(query.Date, out var date)) return Results.NotFound();
            var posted = query.Posted != true ? null : new MarkOutPanels.Posted(query.Out ?? [], query.Slots ?? [], query.Note, null);
            var model = await MarkOutPanels.LoadAsync(api, date, query.Slot, http.User.May(MisePolicies.Plan), posted, ct);
            return new RazorComponentResult<MarkOutPanel>(new { Model = model, Open = false });
        });

        // Marks everyone switched on out for each ticked meal (with the note) and everyone else the caller may change back in.
        app.MapPost("/plan/{week}/out", async Task<IResult> (string week, [FromForm] MarkOutForm form, HttpContext http, MiseApiClient api,
            CancellationToken ct) =>
        {
            if (!Weeks.TryParse(form.Date, out var date)) return Results.NotFound();
            var weekStart = FirstOf(http, date);
            var outIds = (form.Out ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
            var slots = (form.Slots ?? []).Where(s => s is >= 1 and <= 3).Distinct().Order().Select(s => (MealSlot)s).ToList();
            var note = (form.Note ?? "").Trim();
            var canPlan = http.User.May(MisePolicies.Plan);

            var error = slots.Count == 0 ? "Choose at least one meal they'll be out for." : await TryAsync(async () =>
            {
                var people = await api.ListPeopleAsync(ct);
                var absences = await api.ListAbsencesAsync(Weeks.ToText(date), Weeks.ToText(date), ct);
                var mine = people.Where(p => canPlan || p.IsMe).Select(p => p.Id).ToHashSet();
                // Anyone posted whom the caller can't change goes first: the API refuses it before anything is stored.
                var targets = outIds.Where(id => !mine.Contains(id)).Concat(people.Where(p => mine.Contains(p.Id)).Select(p => p.Id));
                foreach (var personId in targets)
                {
                    var wantOut = outIds.Contains(personId);
                    foreach (var slot in slots)
                    {
                        var current = HomeText.AbsenceOf(absences, personId, date, slot);
                        if (wantOut && (current is null || current.Note != note))
                        {
                            await api.SetAbsenceAsync(new Absence { PersonId = personId, Date = Weeks.ToText(date), Slot = slot, Note = note }, ct);
                        }
                        else if (!wantOut && current is not null)
                        {
                            await api.ClearAbsenceAsync(personId, Weeks.ToText(date), slot, ct);
                        }
                    }
                }
            });

            if (error is null)
            {
                return IsHtmx(http) ? await PlanBodyAsync(http, api, weekStart, null, ct) : Results.Redirect($"/mise/plan/{weekStart}");
            }

            if (IsHtmx(http))
            {
                // Back into the sheet, not the plan.
                http.Response.Headers["HX-Retarget"] = "#panel-host";
                http.Response.Headers["HX-Reswap"] = "innerHTML";
                var model = await MarkOutPanels.LoadAsync(api, date, form.Slot, canPlan,
                    new MarkOutPanels.Posted(outIds, form.Slots ?? [], note, error), ct);
                return new RazorComponentResult<MarkOutPanel>(new { Model = model, Open = false });
            }

            var back = new List<string> { $"date={Weeks.ToText(date)}", $"slot={(int)MarkOutPanels.SlotOf(form.Slot)}" };
            back.AddRange(outIds.Select(id => "out=" + Uri.EscapeDataString(id)));
            back.AddRange(slots.Select(s => $"slots={(int)s}"));
            if (note.Length > 0) back.Add("note=" + Uri.EscapeDataString(note));
            back.Add("error=" + Uri.EscapeDataString(error));
            return Results.Redirect($"/mise/plan/{weekStart}/out?{string.Join('&', back)}");
        });

        // The day sheet's toggle: one person in or out for one meal. Back to the day sheet (and, under htmx, the plan behind it).
        app.MapPost("/plan/absences/toggle", async Task<IResult> ([FromForm] ToggleAbsenceForm form, HttpContext http, MiseApiClient api,
            CancellationToken ct) =>
        {
            if (!Weeks.TryParse(form.Date, out var date)) return Results.NotFound();
            var slot = MarkOutPanels.SlotOf(form.Slot);
            var day = Weeks.ToText(date);
            var weekStart = FirstOf(http, date);
            var error = await TryAsync(async () =>
            {
                var absences = await api.ListAbsencesAsync(day, day, ct);
                if (HomeText.AbsenceOf(absences, form.Person ?? "", date, slot) is null)
                {
                    await api.SetAbsenceAsync(new Absence { PersonId = form.Person ?? "", Date = day, Slot = slot }, ct);
                }
                else
                {
                    await api.ClearAbsenceAsync(form.Person ?? "", day, slot, ct);
                }
            });

            if (!IsHtmx(http)) return Results.Redirect($"/mise/plan/{weekStart}/day/{day}{ErrorQuery(error)}");
            var plan = await PlanLoader.LoadAsync(api, day, Today(http), PlanMay.Of(http.User), PlanWays.For(http), null, ct, SignedIn.Name(http.User));
            var panel = await DayPanelModel.LoadAsync(api, plan, date, ct) with { Error = error };
            return new RazorComponentResult<DayPanelUpdate>(new { Model = panel, Behind = await PlanBehindAsync(http, api, day, null, ct) });
        });
    }

    private static readonly string[] PersonFields = ["name", "role", "portion", "age", "allergies", "dislikes"];

    /// <summary>Carries the output-only fields (sign-in, colour) of the stored person onto the typed one.</summary>
    private static void CopyOutputs(Person? from, Person to)
    {
        if (from is null) return;
        to.AvatarColour = from.AvatarColour;
        to.SignedIn = from.SignedIn;
        to.SignInName = from.SignInName;
        to.IsMe = from.IsMe;
    }

    private static async Task<IResult> PeopleListAsync(HttpContext http, MiseApiClient api, string? error, CancellationToken ct)
    {
        if (!IsHtmx(http)) return Results.Redirect("/mise/people" + ErrorQuery(error));
        return new RazorComponentResult<PeopleList>(new { People = await api.ListPeopleAsync(ct), CanEdit = http.User.May(MisePolicies.Kitchen), Error = error });
    }

    /// <summary>Back to a person's panel: the edit page without JS, or the panel fragment (re-read) under htmx.</summary>
    private static async Task<IResult> PersonPanelAsync(HttpContext http, MiseApiClient api, string id, string? error, CancellationToken ct)
    {
        if (!IsHtmx(http)) return Results.Redirect($"/mise/people/{Uri.EscapeDataString(id)}/edit{ErrorQuery(error)}");
        var people = await api.ListPeopleAsync(ct);
        var person = people.FirstOrDefault(p => p.Id == id);
        if (person is null) return await PeopleListAsync(http, api, NoLongerThere, ct);
        http.Response.Headers["HX-Retarget"] = "#panel-host";
        http.Response.Headers["HX-Reswap"] = "innerHTML";
        return new RazorComponentResult<PersonEditPanel>(new { Person = person, People = people, Error = error, CanManage = http.User.IsAdult() });
    }

    private static async Task<IResult> TakeawayListAsync(HttpContext http, MiseApiClient api, string? error, CancellationToken ct)
    {
        if (!IsHtmx(http)) return Results.Redirect("/mise/takeaway" + ErrorQuery(error));
        return new RazorComponentResult<TakeawayPlaceList>(new { Places = await api.ListTakeawayPlacesAsync(ct), CanEdit = http.User.May(MisePolicies.Kitchen), Error = error });
    }

    /// <summary>
    /// The add sheet shown again from what was posted: after a refused add (with the reason) or a "Which days?" step. Under
    /// htmx the sheet comes back into #panel-host; without it, a redirect to the add page carries the form in its query.
    /// </summary>
    private static AddMealRequest AddRequest(AddEntryForm form, string? error) => new()
    {
        Date = form.Date, Slot = form.Slot, Kind = form.Kind, Pick = form.Pick, Servings = form.Servings,
        ExtraToFreeze = form.ExtraToFreeze, Note = form.Note, Error = error, Eaters = form.Eaters, EatersPosted = form.EatersPosted,
        Days = form.Days, DaysPosted = form.DaysPosted, BulkWeek = form.BulkWeek, Cooking = form.Cooking, AheadOn = form.AheadOn, AheadAt = form.AheadAt,
        FreezerCook = form.FreezerCook, FreezerPortions = form.FreezerPortions, With = form.With, Course = form.Course, Separate = form.Separate,
    };

    private static async Task<IResult> AddPanelAgainAsync(HttpContext http, MiseApiClient api, string week, AddEntryForm form, string? error,
        CancellationToken ct)
    {
        if (IsHtmx(http))
        {
            var model = await AddMealModel.LoadAsync(api, week, AddRequest(form, error), Today(http), PlanWays.For(http), ct);
            http.Response.Headers["HX-Retarget"] = "#panel-host";
            http.Response.Headers["HX-Reswap"] = "innerHTML";
            return new RazorComponentResult<AddMealPanel>(new { Model = model with { CanAddPlaces = http.User.May(MisePolicies.Kitchen) }, Open = false });
        }

        var back = new List<string>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value)) back.Add(key + "=" + Uri.EscapeDataString(value.Length > 300 ? value[..300] : value));
        }

        Add("date", form.Date);
        Add("slot", MealSlots.Parse(form.Slot) is null ? null : form.Slot.ToString(CultureInfo.InvariantCulture));
        Add("kind", AddMealChoices.KindName(AddMealChoices.Kind(form.Kind, form.Pick?.FirstOrDefault())));
        foreach (var pick in form.Pick ?? []) Add("pick", pick);
        Add("servings", form.Servings?.ToString(CultureInfo.InvariantCulture));
        Add("extraToFreeze", form.ExtraToFreeze?.ToString(CultureInfo.InvariantCulture));
        Add("note", form.Note);
        foreach (var id in form.Eaters ?? []) Add("eaters", id);
        if (form.EatersPosted) Add("eatersPosted", "true");
        foreach (var day in form.Days ?? []) Add("days", day);
        if (form.DaysPosted) Add("daysPosted", "true");
        Add("bulkWeek", form.BulkWeek);
        Add("cooking", form.Cooking);
        Add("aheadOn", form.AheadOn);
        Add("aheadAt", form.AheadAt);
        Add("with", form.With);
        Add("course", form.Course);
        if (form.Separate) Add("separate", "true");
        if (form.FreezerCook) Add("freezerCook", "true");
        Add("freezerPortions", form.FreezerPortions?.ToString(CultureInfo.InvariantCulture));
        Add("error", error);
        return Results.Redirect($"/mise/plan/{Uri.EscapeDataString(week)}/add?{string.Join('&', back)}");
    }

    /// <summary>
    /// Runs a plan change. A plain post redirects to the week holding <paramref name="dateText"/>, with the API's
    /// reason for a refusal (not enough left in the freezer, already chosen, gone) in ?error=. Under htmx the week's
    /// <see cref="PlanBody"/> comes back, carrying that reason.
    /// </summary>
    private static async Task<IResult> PlanActionAsync(HttpContext http, MiseApiClient api, string? dateText, Func<Task> action, CancellationToken ct) =>
        await PlanAnswerAsync(http, api, dateText, await TryAsync(action), ct);

    private static async Task<IResult> PlanAnswerAsync(HttpContext http, MiseApiClient api, string? dateText, string? error, CancellationToken ct)
    {
        if (!Weeks.TryParse(dateText, out var date)) return Results.Redirect("/mise/plan" + ErrorQuery(error));
        if (!IsHtmx(http)) return Results.Redirect($"/mise/plan/{FirstOf(http, date)}{ErrorQuery(error)}");
        return await PlanBodyAsync(http, api, Weeks.ToText(date), error, ct);
    }

    /// <summary>
    /// A removal refused for its leftovers: asks whether they go too. A plain post goes to the page that asks, with error= so that a change
    /// kept offline is told it wasn't done (js/offline.js), and to= where it can be.
    /// </summary>
    private static IResult AskToRemove(HttpContext http, RemoveModel model, string error)
    {
        if (IsHtmx(http))
        {
            // Into the panel, not the plan.
            http.Response.Headers["HX-Retarget"] = "#panel-host";
            http.Response.Headers["HX-Reswap"] = "innerHTML";
            return new RazorComponentResult<RemovePanel>(new { Model = model, Open = false });
        }

        return Results.Redirect(model.PageUrl + (model.Changed ? "&changed=true" : "")
            + $"&error={Uri.EscapeDataString(error)}&to={Uri.EscapeDataString(model.PageUrl)}");
    }

    private static DateOnly WeekOf(HttpContext http, string? dateText) =>
        Weeks.StartOf(Weeks.TryParse(dateText, out var date) ? date : Today(http), http.RequestServices.GetRequiredService<WeekRule>().Starts);

    private static async Task<IResult> PlanBodyAsync(HttpContext http, MiseApiClient api, string weekText, string? error, CancellationToken ct)
    {
        var model = await PlanBehindAsync(http, api, weekText, error, ct);
        // The panel the action came from has closed, so the address becomes the week's (a reload shows the plan).
        http.Response.Headers["HX-Replace-Url"] = $"/mise/plan/{model.WeekStart}{(model.Earlier ? "?earlier=1" : "")}";
        return new RazorComponentResult<PlanBody>(new { Model = model });
    }

    /// <summary>
    /// The plan to show after a change to a day in <paramref name="weekText"/>'s week: that week, unless the page is on today's and
    /// its range already reaches there (a rolling week's next few days), when it stays where it is.
    /// </summary>
    private static Task<PlanModel> PlanBehindAsync(HttpContext http, MiseApiClient api, string? weekText, string? error, CancellationToken ct)
    {
        var today = Today(http);
        var (range, ways) = (PlanRanges.For(http), PlanWays.For(http));
        var earlier = false;
        if (Uri.TryCreate(http.Request.Headers["HX-Current-URL"].FirstOrDefault(), UriKind.Absolute, out var page))
        {
            var path = page.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var onToday = path is ["mise"] or ["mise", "plan"] || (path is ["mise", "plan", var on, ..] && Weeks.TryParse(on, out var shown) && Weeks.StartOf(shown, ways.WeekStarts) == Weeks.StartOf(today, ways.WeekStarts));
            if (onToday && Weeks.TryParse(weekText, out var date) && PlanRanges.WeeksOf(range, today, ways).Contains(Weeks.StartOf(date, ways.WeekStarts))) weekText = Weeks.ToText(today);
            earlier = onToday && page.Query.Contains("earlier=1", StringComparison.Ordinal);
        }

        return PlanLoader.LoadAsync(api, weekText, today, PlanMay.Of(http.User), ways, error, ct, SignedIn.Name(http.User), null, range, earlier);
    }

    /// <summary>The address of a day's week. The API is given the day itself, so that what's written is by the rule it holds and not the one a page last saw.</summary>
    private static string FirstOf(HttpContext http, DateOnly date) => Weeks.ToText(Weeks.StartOf(date, http.RequestServices.GetRequiredService<WeekRule>().Starts));

    private static IResult BackToList(HttpContext http, ShopList list, string? error) =>
        Results.Redirect((list.IsWeek ? $"/mise/shopping/{FirstOf(http, list.From)}" : list.Url) + ErrorQuery(error));

    /// <summary>When a change kept on the phone was made; null for one made now.</summary>
    private static DateTimeOffset? MadeOffline(HttpContext http) =>
        long.TryParse(http.Request.Headers["X-Foyer-Made"], out var ms) && ms is > 0 and < 253402300799999 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    private static async Task<IResult> ShoppingListAsync(HttpContext http, MiseApiClient api, ShopList of, CancellationToken ct, string? error = null,
        ShoppingView? view = null)
    {
        var list = await api.GetShoppingListAsync(of, ct);
        var people = await api.ListPeopleAsync(ct);
        return new RazorComponentResult<ShoppingListView>(ShoppingListView.For(list, people, http, view ?? ShoppingByMeal.ViewFrom(null, http), error));
    }

    /// <summary>Keeps the shopping list's view for a year, like the theme.</summary>
    internal static void RememberShoppingView(HttpContext http, ShoppingView view, TimeProvider clock) =>
        http.Response.Cookies.Append(ShoppingByMeal.CookieName, ShoppingByMeal.Name(view), ChoiceCookie.Options(http.Request.IsHttps, clock.GetUtcNow()));

    /// <summary>
    /// Sets the servings of a recipe meal on <paramref name="week"/>'s list to what <paramref name="servings"/> works out
    /// from it (0: follow who's eating), keeping who's eating. Without htmx it redirects back to the list (with ?error=).
    /// </summary>
    private static async Task<IResult> ShoppingMealAsync(HttpContext http, MiseApiClient api, string week, string id, Func<MealEntry, int> servings,
        CancellationToken ct)
    {
        if (!ShopList.TryParse(week, out var of)) return Results.NotFound();
        var meal = (await api.GetShoppingListAsync(of, ct)).Meals.FirstOrDefault(m => m.Entry.Id == id && m.Entry.Kind == MealKind.Recipe);
        var error = meal is null ? "That meal isn't on this list any more."
            : await TryAsync(() => api.SetMealEntryEatersAsync(id, meal.Entry.EaterIds, servings(meal.Entry), ct));
        if (!IsHtmx(http)) return BackToList(http, of, error);
        return await ShoppingListAsync(http, api, of, ct, error);
    }

    private static async Task<IResult> FreezerActionAsync(HttpContext http, MiseApiClient api, Func<Task> action, CancellationToken ct)
    {
        var error = await TryAsync(action);
        if (!IsHtmx(http)) return Results.Redirect("/mise/freezer" + ErrorQuery(error));
        var batches = await api.ListFreezerBatchesAsync(false, ct);
        return new RazorComponentResult<FreezerList>(new { Batches = batches, CanEdit = http.User.May(MisePolicies.Freezer), Error = error });
    }

    private static async Task<IResult> PantryActionAsync(HttpContext http, MiseApiClient api, Func<Task> action, CancellationToken ct)
    {
        var error = await TryAsync(action);
        if (!IsHtmx(http)) return Results.Redirect("/mise/pantry" + ErrorQuery(error));
        return new RazorComponentResult<PantryList>(new { Items = await api.ListPantryItemsAsync(ct), Error = error });
    }

    private static async Task<string?> TryAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (ApiValidationException e)
        {
            return e.Fields.Count > 0 ? string.Join(" ", e.Fields.Values) : e.Message;
        }
        catch (ApiNotFoundException)
        {
            return "That's no longer there: someone else may have changed it.";
        }
    }

    private static string ErrorQuery(string? error) => error is null ? "" : "?error=" + Uri.EscapeDataString(error.Length > 300 ? error[..300] : error);

    private static bool IsHtmx(HttpContext http) => http.Request.Headers.ContainsKey("HX-Request");

    private static DateOnly Today(HttpContext http) =>
        Weeks.Today(http.RequestServices.GetRequiredService<TimeProvider>(), http.RequestServices.GetRequiredService<IZones>());

    internal sealed class AddMealQuery
    {
        [FromQuery] public string? Date { get; set; }
        [FromQuery] public int? Slot { get; set; }
        [FromQuery] public string? Kind { get; set; }
        [FromQuery] public string? Q { get; set; }
        [FromQuery] public string[]? Pick { get; set; }
        // Sent by "Who's eating" re-rendering the panel from the form, so what was typed stays.
        // Text, as a blank number box sends "servings=" (which an int? refuses with a 400).
        [FromQuery] public string? Servings { get; set; }
        [FromQuery] public string? ExtraToFreeze { get; set; }
        [FromQuery] public string? Note { get; set; }
        [FromQuery] public string[]? Eaters { get; set; }
        [FromQuery] public string? EatersPosted { get; set; }
        // "Which days?": the ticked days (YYYY-MM-DD:slot), that the form carried them, the week shown, cook once or each time.
        [FromQuery] public string[]? Days { get; set; }
        [FromQuery] public string? DaysPosted { get; set; }
        [FromQuery] public string? BulkWeek { get; set; }
        [FromQuery] public string? Cooking { get; set; }
        // "Cook it all on…": the day, and when to start.
        [FromQuery] public string? AheadOn { get; set; }
        [FromQuery] public string? AheadAt { get; set; }
        // "Just for the freezer" and its portions.
        [FromQuery] public string? FreezerCook { get; set; }
        [FromQuery] public string? FreezerPortions { get; set; }
        // The meal a dish is being added to, and which part of it.
        [FromQuery] public string? With { get; set; }
        [FromQuery] public string? Course { get; set; }
        [FromQuery] public string? Separate { get; set; }

        public AddMealRequest ToRequest() => new()
        {
            Date = Date, Slot = Slot, Kind = Kind, Q = Q, Pick = Pick, Servings = Number(Servings), ExtraToFreeze = Number(ExtraToFreeze), Note = Note,
            Eaters = Eaters, EatersPosted = EatersPosted == "true", Days = Days, DaysPosted = DaysPosted == "true", BulkWeek = BulkWeek, Cooking = Cooking, AheadOn = AheadOn, AheadAt = AheadAt,
            FreezerCook = FreezerCook == "true", FreezerPortions = Number(FreezerPortions), With = With, Course = Course, Separate = Separate == "true",
        };

        private static int? Number(string? text) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    internal sealed record AddEntryForm
    {
        public string? Date { get; set; }
        public int Slot { get; set; }
        public string? Kind { get; set; }
        /// <summary>The add panel's ticked rows: r:, f:, l: or t: and an id (several for recipes and freezer meals).</summary>
        public string[]? Pick { get; set; }
        /// <summary>The older r:/f: field (Cook's "Plan for tonight", the day cards).</summary>
        public string? Meal { get; set; }
        public string? Note { get; set; }
        public int? Servings { get; set; }
        public int? ExtraToFreeze { get; set; }
        public string? Mode { get; set; }
        /// <summary>Who's ticked under "Who's eating".</summary>
        public string[]? Eaters { get; set; }
        /// <summary>The ids the defaults tick (comma-separated): ticking exactly those sends no eaters.</summary>
        public string? EatersDefault { get; set; }
        /// <summary>The form showed "Who's eating" (so no <see cref="Eaters"/> means nobody ticked).</summary>
        public bool EatersPosted { get; set; }
        /// <summary>"Which days?": the ticked days, as YYYY-MM-DD:slot (see <see cref="BulkDays"/>).</summary>
        public string[]? Days { get; set; }
        /// <summary>The form showed "Which days?" (so no <see cref="Days"/> means none ticked).</summary>
        public bool DaysPosted { get; set; }
        /// <summary>The first day of the week "Which days?" showed.</summary>
        public string? BulkWeek { get; set; }
        /// <summary>"once" or "each"; empty follows the recipe.</summary>
        public string? Cooking { get; set; }
        /// <summary>"Cook it all on…" a day before the first ticked; empty cooks it on that one.</summary>
        public string? AheadOn { get; set; }
        /// <summary>When to start then (HH:mm).</summary>
        public string? AheadAt { get; set; }
        /// <summary>"Just for the freezer": nobody eats it; it cooks <see cref="FreezerPortions"/> to freeze.</summary>
        public bool FreezerCook { get; set; }
        public int? FreezerPortions { get; set; }
        /// <summary>The planned meal to add a dish to.</summary>
        public string? With { get; set; }
        /// <summary>The part of it the dish is; empty follows the recipe.</summary>
        public string? Course { get; set; }
        /// <summary>Several ticked rows are separate meals, not one.</summary>
        public bool Separate { get; set; }

        /// <summary>The form to show again once the first picks are planned: just the <paramref name="left"/> ones, on the
        /// slot's defaults (who's eating, servings and extra to freeze went with the first meal).</summary>
        public AddEntryForm Rest(IEnumerable<MealEntry> left, string? with) => new()
        {
            Date = Date, Slot = Slot, Kind = Kind, Mode = Mode, With = with, Course = Course, Separate = Separate,
            Pick = [.. left.Select(AddMealChoices.PickOf)],
        };
    }

    internal sealed class EatersForm
    {
        /// <summary>The week the panel was opened from.</summary>
        public string? Week { get; set; }
        public string[]? Eaters { get; set; }
        public string? EatersDefault { get; set; }
        public bool EatersPosted { get; set; }
        /// <summary>Typed servings; blank works them out from who's eating.</summary>
        public int? Servings { get; set; }
        /// <summary>"shopping" when the panel was opened from the shopping list.</summary>
        public string? From { get; set; }
    }

    internal sealed class MarkOutQuery
    {
        [FromQuery] public string? Date { get; set; }
        [FromQuery] public int? Slot { get; set; }
        [FromQuery(Name = "out")] public string[]? Out { get; set; }
        [FromQuery] public int[]? Slots { get; set; }
        [FromQuery] public string? Note { get; set; }
        /// <summary>Set by the sheet's own re-render: read who's out from the form, not from what's stored.</summary>
        [FromQuery] public bool? Posted { get; set; }
    }

    internal sealed class PizzaLaterForm
    {
        /// <summary>The meal's own day, to come back to.</summary>
        public string? Date { get; set; }
        /// <summary>The day they're for.</summary>
        public string? On { get; set; }
        public int? Slot { get; set; }
        public int? Count { get; set; }
        /// <summary>Which kind; blank for any of them.</summary>
        public string? Which { get; set; }
    }

    internal sealed class MarkOutForm
    {
        public string? Date { get; set; }
        /// <summary>The meal the sheet was opened on.</summary>
        public int? Slot { get; set; }
        /// <summary>The meals ticked under "Out for" (1–3).</summary>
        public int[]? Slots { get; set; }
        /// <summary>The people switched out.</summary>
        public string[]? Out { get; set; }
        public string? Note { get; set; }
    }

    internal sealed class ToggleAbsenceForm
    {
        public string? Person { get; set; }
        public string? Date { get; set; }
        public int? Slot { get; set; }
        public string? Week { get; set; }
    }

    internal sealed class NotSameForm
    {
        public string? Ingredient { get; set; }
        /// <summary>The link that was suggested.</summary>
        public string? Link { get; set; }
        public bool NotSame { get; set; }
        public string? Week { get; set; }
    }

    internal sealed class ProductForm
    {
        public string? Id { get; set; }
        public string? Ingredient { get; set; }
        /// <summary>The recipe the form was opened from; the link is its own only with <see cref="OnlyRecipe"/>.</summary>
        public string? Recipe { get; set; }
        public bool OnlyRecipe { get; set; }
        /// <summary>One tap on a product already bought for something similar.</summary>
        public bool Same { get; set; }
        public string? Week { get; set; }
        public string? Url { get; set; }
        public string? Name { get; set; }
        public double? PackQuantity { get; set; }
        public string? PackUnit { get; set; }
        public bool Usual { get; set; }
    }

    internal sealed class FreezerForm
    {
        public string? Name { get; set; }
        public string? RecipeId { get; set; }
        /// <summary>Portions in each container when adding; the total left when editing.</summary>
        public int? Portions { get; set; }
        public int? Containers { get; set; }
        public int? PerContainer { get; set; }
        public string? Part { get; set; }
        /// <summary>The recipe that finishes the meal; "" for none.</summary>
        public string? FinishRecipeId { get; set; }
        public string? FrozenOn { get; set; }
        public string? Note { get; set; }
    }

    internal sealed class SavedMealPost
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Mode { get; set; }
        public string? Revision { get; set; }
        public string[]? Dish { get; set; }
        public string[]? Course { get; set; }
        public string[]? Remove { get; set; }
        public string? AddRecipe { get; set; }
        public string? AddNote { get; set; }
        public string? AddCourse { get; set; }
    }

    internal sealed class TakeawayForm
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? MenuUrl { get; set; }
        public string? Note { get; set; }
    }

    internal sealed class PersonSaveForm
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Role { get; set; }
        public string? Portion { get; set; }
        public string? Age { get; set; }
        public string? Allergies { get; set; }
        /// <summary>The form had "They have none" on it: unticked isn't sent, and one from before it knew says nothing.</summary>
        public bool AllergiesAsked { get; set; }
        public bool AllergiesNone { get; set; }
        public string? Dislikes { get; set; }
    }

    internal sealed class LinkForm
    {
        public string? From { get; set; }
    }

    internal sealed class MergeForm
    {
        public string? Other { get; set; }
        public string? Confirm { get; set; }
    }

    internal sealed class PantryForm
    {
        public string? Name { get; set; }
        public int Location { get; set; }
        public string? Note { get; set; }
        public bool InSeason { get; set; }
    }

    internal sealed class AdjustForm
    {
        public int Delta { get; set; }
    }

    internal sealed class ServingsForm
    {
        /// <summary>Typed servings; blank (or what who's eating works out to) follows who's eating. Text, as a blank box
        /// posts "servings=".</summary>
        public string? Servings { get; set; }
    }

    internal sealed class PartForm
    {
        public string? Date { get; set; }
        /// <summary>The day it's done (yyyy-MM-dd) and the time ("HH:mm"); with "done", when it was, if not just now.</summary>
        public string? On { get; set; }
        public string? At { get; set; }
        /// <summary>"1": back to where the plan would have it.</summary>
        public string? Usual { get; set; }
        /// <summary>"1": it isn't done after all.</summary>
        public string? Undo { get; set; }
    }

    internal sealed class ServeTimeForm
    {
        public string? Date { get; set; }
        /// <summary>"HH:mm", as an &lt;input type=time&gt; sends it; empty clears.</summary>
        public string? Serve { get; set; }
        /// <summary>"1": take the serve time away.</summary>
        public string? Clear { get; set; }
    }

    internal sealed class PackWeightForm
    {
        /// <summary>The list it was typed on.</summary>
        public string? List { get; set; }
        /// <summary>As <see cref="MealRoasts.ParseKg"/> reads it.</summary>
        public string? Kg { get; set; }
    }

    internal sealed class RoastWeightForm
    {
        public string? Date { get; set; }
        /// <summary>The weight as typed, in kg: "2.9", "2,9", "2.9 kg".</summary>
        public string? Kg { get; set; }
        /// <summary>A <see cref="Doneness"/> name, e.g. "MediumRare"; missing means the guide's default.</summary>
        public string? Doneness { get; set; }
        /// <summary>"1": take the weight and doneness away.</summary>
        public string? Clear { get; set; }
    }

    internal sealed class CooksForm
    {
        public string? Date { get; set; }
        /// <summary>The ids of the people ticked.</summary>
        public string[]? Cook { get; set; }
        /// <summary>"1": nobody's cooking it yet.</summary>
        public string? Clear { get; set; }
    }

    internal sealed class PicksForm
    {
        public string? Date { get; set; }
        /// <summary>The names of the lines ticked.</summary>
        public string[]? Pick { get; set; }
        /// <summary>"1": back to the recipe's defaults.</summary>
        public string? Reset { get; set; }
    }

    internal sealed class DayForm
    {
        public int? Extra { get; set; }
        public string? Date { get; set; }
        /// <summary>The leftovers the person was shown, which go too.</summary>
        public string[]? Also { get; set; }
    }

    internal sealed class CookOnceForm
    {
        public string? Date { get; set; }
        public string? First { get; set; }
        public string? Later { get; set; }
        public string? Etag { get; set; }
    }

    internal sealed class MoveForm
    {
        /// <summary>The week to come back to.</summary>
        public string? Week { get; set; }
        /// <summary>Where the meal goes (move) or the leftovers night.</summary>
        public string? Date { get; set; }
        public int Slot { get; set; }
        public bool Swap { get; set; }
        public string? Reason { get; set; }
        public int? Servings { get; set; }
        /// <summary>For a skip, the leftovers the panel said go too.</summary>
        public string[]? Also { get; set; }
    }

    internal sealed class ShoppedForm
    {
        public bool Shopped { get; set; }
        /// <summary>Only what's ticked was got.</summary>
        public bool Only { get; set; }
    }

    internal sealed class CheckForm
    {
        public string? Key { get; set; }
        /// <summary>Several items given the one answer ("Have them all").</summary>
        public string[]? Keys { get; set; }
        /// <summary>What the items showed, so that a tick is for no more than that.</summary>
        public string[]? Seen { get; set; }
        public bool Checked { get; set; }
    }

    /// <summary>How many steps the recipe editor's form was sent with.</summary>
    private static int StepsIn(IFormCollection form) =>
        form.Keys.Count(k => k.StartsWith("Form.Steps[", StringComparison.Ordinal) && k.EndsWith("].Text", StringComparison.Ordinal));

    /// <summary>A page that goes on to Coles, and not a redirect: Chrome holds a redirect after a form to the <c>form-action</c> of the page the form is on, and Coles may send it on again to addresses of its own.</summary>
    private static IResult OnToColes(string url)
    {
        var to = System.Net.WebUtility.HtmlEncode(url);
        return Results.Content($"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><meta name="color-scheme" content="light dark"><meta http-equiv="refresh" content="0; url={to}"><title>Opening Coles</title></head>
            <body><p>Opening Coles. <a href="{to}">Open it yourself</a> if nothing happens.</p></body></html>
            """, "text/html; charset=utf-8");
    }
}
