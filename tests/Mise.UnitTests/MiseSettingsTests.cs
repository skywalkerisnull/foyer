using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Pantry.V1;
using Mise.Contracts.Household.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Products.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server;
using Mise.Server.Coles;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Household;
using Mise.Server.Mcp;
using Mise.Server.Notifications;
using Mise.Server.Plans;
using Mise.Server.Products;
using Mise.Server.Recipes;
using Mise.Server.Web;
using Mise.Server.Web.Components.Cooking;
using Mise.Server.Web.Components.Cooking.Timers;
using Mise.Server.Web.Components.Plan;
using Mise.Server.Web.Components.Recipes;
using Mise.UnitTests.Ui;
using Mise.UnitTests.Web;
using static Mise.UnitTests.Web.PlanSamples;

namespace Mise.UnitTests;

/// <summary>What each of Mise's settings does, and that until somebody sets one Mise does what it always has (ADR-0019).</summary>
public class MiseSettingsTests
{
    private static readonly DateOnly Thursday = new(2026, 12, 24);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PlanWays Ways(Chosen settings) => PlanWays.For(Asking.With(settings));

    /// <summary>These are what Mise had fixed before any of them could be set: one that changes here changes it for a home that never chose.</summary>
    [Theory]
    [InlineData("mise.coles", "false")]
    [InlineData("mise.week_starts", "Saturday")]
    [InlineData("mise.plan_range", "rolling")]
    [InlineData("mise.plan_days_back", "2")]
    [InlineData("mise.plan_days_shown", "7")]
    [InlineData("mise.weeks_to_jump", "4")]
    [InlineData("mise.weeks_ahead", "3")]
    [InlineData("mise.snacks_always", "false")]
    [InlineData("mise.supper_always", "false")]
    [InlineData("mise.new_meal_slot", "dinner")]
    [InlineData("mise.which_days_slots", "lunch,dinner")]
    [InlineData("mise.most_days_at_once", "14")]
    [InlineData("mise.free_night_reach", "14")]
    [InlineData("mise.shelf_results", "12")]
    [InlineData("mise.shelf_garden", "4")]
    [InlineData("mise.meal_ticks", "usual")]
    [InlineData("mise.meals_first", "first")]
    [InlineData("mise.part_words", "")]
    [InlineData("mise.leftovers_latest", "6")]
    [InlineData("mise.fridge_days", "3")]
    [InlineData("mise.offer_cook_once", "true")]
    [InlineData("mise.freezer_stale", "3")]
    [InlineData("mise.freezer_only_portions", "8")]
    [InlineData("mise.serves_when_unknown", "4")]
    [InlineData("mise.new_recipe_serves", "4")]
    [InlineData("mise.child_portion", "0.75")]
    [InlineData("mise.new_guide_oven", "180")]
    [InlineData("mise.measures", "20")]
    [InlineData("mise.shopping_view", "all")]
    [InlineData("mise.products_first", "25")]
    [InlineData("mise.shop_ahead", "7")]
    [InlineData("mise.fresh_shop_keeps_home", "true")]
    [InlineData("mise.coles_store", "0")]
    [InlineData("mise.eat_at", "18:30")]
    [InlineData("mise.oven_heats", "20")]
    [InlineData("mise.air_fryer_heats", "3")]
    [InlineData("mise.doneness", "usual")]
    [InlineData("mise.kept_offline", "2")]
    [InlineData("mise.start_by_ahead", "15")]
    [InlineData("mise.early_steps_at", "18:00")]
    [InlineData("mise.early_steps_ahead", "30")]
    [InlineData("mise.early_steps_worth", "7200")]
    [InlineData("mise.chime_loud", "usual")]
    [InlineData("mise.alarm_every", "10")]
    [InlineData("mise.screen_on", "true")]
    [InlineData("mise.cook_tab_turns", "15")]
    [InlineData("mise.alarm_for", "120")]
    [InlineData("mise.finish_asks", "30")]
    [InlineData("mise.start_by_worth", "600")]
    [InlineData("mise.timers_worth", "300")]
    [InlineData("mise.thaw_worth", "43200")]
    [InlineData("mise.plan_news_worth", "3600")]
    [InlineData("mise.notices_look", "30")]
    [InlineData("mise.timer_presets", "1,3,5,8,10,12,15,20")]
    [InlineData("mise.timer_starts_at", "10")]
    [InlineData("mise.timers_listed", "12")]
    [InlineData("mise.cooks_listed", "24")]
    [InlineData("mise.most_packs", "99")]
    [InlineData("mise.recipes_page", "50")]
    [InlineData("mise.recipes_page_most", "200")]
    [InlineData("mise.import_size", "3145728")]
    [InlineData("mise.import_tags", "20")]
    [InlineData("mise.import_wait", "15")]
    [InlineData("mise.coles_search_page", "100")]
    [InlineData("mise.coles_search_pages", "3")]
    [InlineData("mise.coles_search_tries", "2")]
    [InlineData("mise.coles_search_wait", "10")]
    [InlineData("mise.products_kept", "30")]
    [InlineData("mise.nothing_kept", "1")]
    [InlineData("mise.pizza_size", "300")]
    [InlineData("mise.pizza_count", "4")]
    [InlineData("mise.pizza_sizes_in", "cm")]
    [InlineData("mise.cook_help", "true")]
    [InlineData("mise.cook_photos_kept", "cook")]
    [InlineData("mise.cook_photo_side", "1280")]
    [InlineData("mise.cook_questions", "30")]
    [InlineData("mise.cook_photo_file", "15728640")]
    [InlineData("mise.recipe_photo_side", "1600")]
    [InlineData("mise.recipe_photos_each", "20")]
    [InlineData("mise.ask_next_time", "true")]
    [InlineData("mise.suggest_changes", "true")]
    [InlineData("mise.recipe_notes_each", "30")]
    [InlineData("mise.timer_more", "5")]
    public void Until_its_set_Mise_does_as_it_always_has(string id, string usual) => Assert.Equal(usual, MiseSettings.All.Single(s => s.Id == id).Usual);

    [Fact]
    public void Every_one_says_what_it_was_before() =>
        Assert.Equal(MiseSettings.All.Count, typeof(MiseSettingsTests).GetMethod(nameof(Until_its_set_Mise_does_as_it_always_has))!.GetCustomAttributes(typeof(InlineDataAttribute), false).Length);

    [Fact]
    [Setting("mise.fridge_days")]
    public void Leftovers_keep_in_the_fridge_as_long_as_the_home_says()
    {
        Assert.Equal((1, 5), (MiseSettings.FridgeDays.Least, MiseSettings.FridgeDays.Most));
        var ways = Ways(new Chosen().With(MiseSettings.FridgeDays, 5));
        Assert.Equal((5, 3), (ways.Keeps, PlanWays.Usual.Keeps));
        Assert.Equal(2, Ways(new Chosen().With(MiseSettings.FridgeDays, 5).With(MiseSettings.LeftoversLatest, 2)).Keeps);
        var roast = new MealEntry { Id = "roast", Kind = MealKind.Recipe, Status = MealEntryStatus.Planned, RecipeTitle = "Roast", Date = Weeks.ToText(Thursday.AddDays(-5)), Slot = MealSlot.Dinner };
        Assert.Equal("", Assert.Single(AddMealChoices.Leftovers(Thursday, [roast], 6, ways.FridgeDays).Usable).Warn ?? "");
        Assert.Equal("Freeze it", Assert.Single(AddMealChoices.Leftovers(Thursday, [roast], 6, 3).Usable).Warn);
    }

    /// <summary>Leftovers can only be made shorter than the usual six days.</summary>
    [Fact]
    [Setting("mise.leftovers_latest")]
    public void Leftovers_can_be_made_shorter_and_never_longer()
    {
        Assert.Equal(6, MiseSettings.LeftoversLatest.Most);
        Assert.Equal(3, LeftoversRules.FridgeDays);
        string? On(int days, int latest) => LeftoversRules.CheckSource(MealKind.Recipe, MealEntryStatus.Planned, Thursday, Thursday.AddDays(days), latest);

        Assert.Null(On(2, latest: 2));
        Assert.Equal("That's more than 2 days after the meal: too long.", On(3, latest: 2));
        Assert.Equal("That's more than a day after the meal: too long.", On(2, latest: 1));
        Assert.Equal("Cook once covers up to 2 days after it's cooked: Sunday 27 is 3 days on. Pick fewer days or cook each time.",
            MealBatches.CookOnceProblem([new(Thursday, MealSlot.Dinner), new(Thursday.AddDays(3), MealSlot.Dinner)], 2));

        var roast = Entry("roast", "2026-12-20", "Roast", MealKind.Recipe);
        Assert.Single(AddMealChoices.Leftovers(Thursday, [roast], 4, 3).Usable);
        Assert.Empty(AddMealChoices.Leftovers(Thursday, [roast], 3, 3).Usable);
    }

    [Fact]
    [Setting("mise.leftovers_latest")]
    public void Leftovers_planned_before_it_was_made_shorter_still_move_with_their_meal()
    {
        var (roast, rolls) = (Guid.NewGuid(), Guid.NewGuid());
        PlanItem[] items = [new(roast, Thursday, MealSlot.Dinner, MealKind.Recipe, MealEntryStatus.Planned, null), new(rolls, Thursday.AddDays(5), MealSlot.Dinner, MealKind.Leftovers, MealEntryStatus.Planned, roast)];
        Assert.Equal(2, MovePlanner.Plan(roast, Thursday.AddDays(1), MealSlot.Dinner, false, items, Thursday, 2, 14).Moves.Count);
        // But no further from it than they were.
        var refused = Assert.Throws<MoveRefusedException>(() => MovePlanner.Plan(rolls, Thursday.AddDays(6), MealSlot.Dinner, false, items, Thursday, 2, 14));
        Assert.Equal("Leftovers have to stay 1 to 2 days after the meal they come from.", refused.Message);
    }

    [Theory]
    [Setting("mise.plan_days_back")]
    [Setting("mise.plan_days_shown")]
    [InlineData(2, 7, "2026-12-22", "2026-12-28")]
    [InlineData(0, 5, "2026-12-24", "2026-12-28")]
    [InlineData(6, 14, "2026-12-18", "2026-12-31")]
    [InlineData(6, 5, "2026-12-18", "2026-12-24")] // however few, today is there
    public void A_rolling_week_is_as_long_as_was_chosen(int back, int shown, string from, string to)
    {
        var ways = Ways(new Chosen().With(MiseSettings.DaysBack, back).With(MiseSettings.DaysShown, shown));
        Assert.Equal((from, to), (Weeks.ToText(PlanRanges.Window(PlanRange.Rolling, Thursday, ways).From), Weeks.ToText(PlanRanges.Window(PlanRange.Rolling, Thursday, ways).To)));
        Assert.Contains(PlanRanges.WeeksOf(PlanRange.Rolling, Thursday, ways), w => w == Weeks.StartOf(DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture), DayOfWeek.Saturday));
    }

    [Fact]
    [Setting("mise.plan_range")]
    public void The_plan_opens_as_the_home_chose_until_a_screen_remembers_its_own()
    {
        var settings = new Chosen().With(MiseSettings.PlanRange, "fortnight");
        Assert.Equal(PlanRange.Fortnight, PlanRanges.For(Asking.With(settings)));
        Assert.Equal(PlanRange.Week, PlanRanges.For(Asking.With(settings, "mise-plan-range", "week")));
        Assert.Equal(PlanRange.Fortnight, PlanRanges.For(Asking.With(settings, "mise-plan-range", "nonsense")));
        Assert.Equal(PlanRanges.All.Select(r => r.Name), MiseSettings.PlanRange.Choices!.Select(c => c.Value));
    }

    [Fact]
    [Setting("mise.shopping_view")]
    public void The_list_opens_as_the_home_chose_until_a_screen_remembers_its_own()
    {
        var settings = new Chosen().With(MiseSettings.ShoppingView, "meal");
        Assert.Equal(ShoppingView.Meal, ShoppingByMeal.ViewFrom(null, Asking.With(settings)));
        Assert.Equal(ShoppingView.All, ShoppingByMeal.ViewFrom(null, Asking.With(settings, "mise-shopping-view", "all")));
        Assert.Equal(ShoppingView.All, ShoppingByMeal.ViewFrom("all", Asking.With(settings)));
    }

    [Fact]
    [Setting("mise.weeks_to_jump")]
    public async Task Week_of_lists_as_many_weeks_as_was_chosen()
    {
        var root = await UiRenderer.RenderAsync<WeekNav>(new Dictionary<string, object?> { ["BasePath"] = "/mise/plan", ["Start"] = Saturday, ["Today"] = Thursday },
            s => s.AddSettings(new Chosen().With(MiseSettings.WeeksToJump, 9)));
        Assert.Equal(9, root.QuerySelectorAll(".menu a").Length);
    }

    [Fact]
    [Setting("mise.weeks_ahead")]
    public void Which_days_goes_on_as_far_as_was_chosen()
    {
        Assert.Equal(Saturday.AddDays(7), BulkDays.Clamp(Saturday.AddDays(60), Saturday, 1));
        var model = new AddMealModel(WeekStart, Thursday, MealSlot.Dinner, MealKind.Recipe, null, null, [], [], null, null, null, null) { BulkWeek = Saturday.AddDays(21) };
        Assert.False(model.CanStepOn);
        Assert.True((model with { Ways = Ways(new Chosen().With(MiseSettings.WeeksAhead, 4)) }).CanStepOn);
    }

    [Fact]
    [Setting("mise.snacks_always")]
    [Setting("mise.supper_always")]
    public void Snacks_and_supper_are_there_when_used_or_always()
    {
        var day = new DayPlan(Thursday, []);
        IEnumerable<string> Shown(Chosen settings) => PlanView.Shown(Ways(settings), day).Select(s => s.Name);
        Assert.Equal(["Breakfast", "Lunch", "Dinner"], Shown(new()));
        Assert.Equal(["Breakfast", "Lunch", "Snacks", "Dinner"], Shown(new Chosen().With(MiseSettings.SnacksAlways, true)));
        Assert.Equal(["Breakfast", "Lunch", "Dinner", "Supper"], Shown(new Chosen().With(MiseSettings.SupperAlways, true)));
    }

    [Fact]
    [Setting("mise.new_meal_slot")]
    public async Task A_new_meal_starts_as_the_one_chosen()
    {
        var settings = new Chosen().With(MiseSettings.NewMealSlot, "lunch");
        Assert.Equal((MealSlot.Dinner, MealSlot.Lunch), (Ways(new()).NewMeal, Ways(settings).NewMeal));
        var card = await UiRenderer.RenderAsync<AddToPlanCard>(new Dictionary<string, object?> { ["RecipeId"] = "r", ["RecipeTitle"] = "Pie", ["Today"] = Thursday }, s => s.AddSettings(settings));
        Assert.Equal("Lunch", card.QuerySelector("#add-plan-meal option[selected]")!.TextContent.Trim());
        // Every slot there is can be chosen, and none that isn't.
        Assert.Equal(PlanView.Slots.Select(s => s.Name), MiseSettings.NewMealSlot.Choices!.Select(c => c.Name));
    }

    [Theory]
    [Setting("mise.which_days_slots")]
    [InlineData("dinner", MealSlot.Dinner)]
    [InlineData("lunch,dinner", MealSlot.Lunch, MealSlot.Dinner)]
    [InlineData("breakfast,lunch,dinner", MealSlot.Breakfast, MealSlot.Lunch, MealSlot.Dinner)]
    [InlineData("breakfast,lunch,snacks,dinner,supper", MealSlot.Breakfast, MealSlot.Lunch, MealSlot.Snacks, MealSlot.Dinner, MealSlot.Supper)]
    public void Which_days_has_the_meals_chosen_and_the_one_opened(string chosen, params MealSlot[] slots)
    {
        var model = new AddMealModel(WeekStart, Thursday, MealSlot.Dinner, MealKind.Recipe, null, null, [], [], null, null, null, null) { Ways = Ways(new Chosen().With(MiseSettings.WhichDaysSlots, chosen)) };
        Assert.Equal(slots, model.PickerSlots);
        Assert.Contains(MealSlot.Supper, (model with { Slot = MealSlot.Supper, BulkDaysTicked = [] }).PickerSlots);
    }

    [Fact]
    [Setting("mise.most_days_at_once")]
    public void One_meal_goes_on_no_more_days_than_was_chosen()
    {
        BatchDay[] days = [.. Enumerable.Range(0, 8).Select(d => new BatchDay(Saturday.AddDays(d), MealSlot.Lunch))];
        Assert.Null(MealBatches.CheckDays(days, 8));
        Assert.Equal("That's a lot of days: keep it to 7.", MealBatches.CheckDays(days, 7));
    }

    [Fact]
    [Setting("mise.free_night_reach")]
    public void A_free_night_is_looked_for_as_far_as_was_chosen()
    {
        // Last night's soup swaps with tonight's pie, and every night for ten days is taken.
        var (soup, pie) = (Guid.NewGuid(), Guid.NewGuid());
        PlanItem Dinner(Guid id, int on) => new(id, Thursday.AddDays(on), MealSlot.Dinner, MealKind.Recipe, MealEntryStatus.Planned, null);
        PlanItem[] items = [Dinner(soup, -1), Dinner(pie, 0), .. Enumerable.Range(1, 9).Select(d => Dinner(Guid.NewGuid(), d))];
        Assert.Equal(Thursday.AddDays(10), MovePlanner.Plan(soup, Thursday, MealSlot.Dinner, true, items, Thursday, 6, 14).Moves.Single(m => m.Id == pie).Date);
        var refused = Assert.Throws<MoveRefusedException>(() => MovePlanner.Plan(soup, Thursday, MealSlot.Dinner, true, items, Thursday, 6, 7));
        Assert.Equal("There's no free night in the next 7 days for that meal.", refused.Message);
    }

    [Fact]
    [Setting("mise.shelf_results")]
    [Setting("mise.shelf_garden")]
    public void The_shelf_shows_as_many_as_was_chosen()
    {
        var ways = Ways(new Chosen().With(MiseSettings.ShelfResults, 5).With(MiseSettings.ShelfGarden, 6));
        Recipe[] pies = [.. Enumerable.Range(0, 20).Select(i => new Recipe { Id = $"{i}", Title = $"Pie {i}" })];
        RecipeMatch[] matches = [.. pies.Select(p => new RecipeMatch { RecipeId = p.Id, Title = p.Title })];
        var garden = new PantryItem { Name = "Zucchini", Location = PantryLocation.Garden, InSeason = true };
        Assert.Equal(5, Shelf.Build("pie", Thursday, [], [], [], [], [], pies, ways).SearchResults.Count);
        Assert.Equal(6, Shelf.Build(null, Thursday, [], [], [garden], matches, [], [], ways).Garden.Count);
        Assert.Equal((12, 4), (Shelf.Build("pie", Thursday, [], [], [], [], [], pies).SearchResults.Count, Shelf.Build(null, Thursday, [], [], [garden], matches, [], []).Garden.Count));
    }

    [Theory]
    [Setting("mise.freezer_stale")]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void A_frozen_meal_is_old_when_the_home_says(int months, bool stale) => Assert.Equal(stale, FreezerGrpcService.IsStale(new(2026, 11, 1), Thursday, months));

    [Fact]
    [Setting("mise.freezer_only_portions")]
    [Setting("mise.serves_when_unknown")]
    public void The_plan_hears_what_was_chosen_of_portions()
    {
        var ways = Ways(new Chosen().With(MiseSettings.FreezerOnlyPortions, 12).With(MiseSettings.ServesWhenUnknown, 2));
        Assert.Equal((12, 2), (ways.FreezerPortions, ways.Serves));
        var model = new AddMealModel(WeekStart, null, MealSlot.Dinner, MealKind.Freezer, null, null, [], [], null, null, null, null);
        Assert.Equal((4, 2), (model.PerDayServings, (model with { Ways = ways }).PerDayServings));
    }

    [Fact]
    [Setting("mise.new_recipe_serves")]
    [Setting("mise.import_tags")]
    public void A_new_recipe_serves_what_was_chosen_when_nothing_says()
    {
        Assert.Equal(6, RecipeForm.New(6).Servings);
        const string Page = """<script type="application/ld+json">{"@type":"Recipe","name":"Soup","keywords":"a,b,c"}</script>""";
        var soup = RecipeImporter.ExtractFromHtml(Page, 6, 2)!;
        Assert.Equal((6, "a,b"), (soup.Servings, string.Join(',', soup.Tags)));
        Assert.Equal(3, RecipeImporter.ExtractFromHtml(Page.Replace("\"name\"", "\"recipeYield\":\"3 bowls\",\"name\""), 6, 2)!.Servings);
    }

    [Theory]
    [Setting("mise.child_portion")]
    [InlineData("0.5", "0.5")]
    [InlineData("0.75", "0.75")]
    [InlineData("1", "1")]
    public void A_new_child_has_the_portion_chosen_and_an_adult_a_whole_one(string chosen, string portion)
    {
        var settings = new Chosen().With(MiseSettings.ChildPortion, chosen);
        Assert.Equal(portion, PeopleRules.DefaultPortion(HouseholdRole.Child, settings).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1m, PeopleRules.DefaultPortion(HouseholdRole.Parent, settings));
    }

    [Fact]
    [Setting("mise.new_guide_oven")]
    public void A_new_guide_starts_at_the_oven_chosen() => Assert.Equal(160, RoastForm.New(160).OvenC);

    [Fact]
    [Setting("mise.measures")]
    public void A_tablespoon_is_as_big_as_the_home_says()
    {
        int Packs(string chosen, double spoons) => ProductPacks.Needed([new Amount { Quantity = spoons, Unit = "tbsp" }], 100, "ml", ProductPacks.Tablespoon(chosen));
        Assert.Equal((2, 1), (Packs("20", 6), Packs("15", 6)));
        // Nothing else changes, and each choice is one it can read.
        Assert.Equal(ProductPacks.Needed([new Amount { Quantity = 2, Unit = "cup" }], 100, "ml"), ProductPacks.Needed([new Amount { Quantity = 2, Unit = "cup" }], 100, "ml", 15));
        Assert.All(MiseSettings.Measures.Choices!, c => Assert.InRange(ProductPacks.Tablespoon(c.Value), 15, 20));
        Assert.Equal(ProductPacks.Australian, ProductPacks.Tablespoon(MiseSettings.Measures.Usual));
    }

    [Fact]
    [Setting("mise.timer_presets")]
    [Setting("mise.timer_starts_at")]
    public async Task A_new_timer_offers_the_minutes_chosen()
    {
        var model = new KitchenTimersModel([], DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, 1);
        var root = await UiRenderer.RenderAsync<KitchenTimerAdd>(new Dictionary<string, object?> { ["Model"] = model },
            s => s.AddSettings(new Chosen().With<IReadOnlyList<int>>(MiseSettings.TimerPresets, [2, 7, 7, 25]).With(MiseSettings.TimerStartsAt, 30)));
        Assert.Equal(["2 min", "7 min", "25 min"], root.QuerySelectorAll("button[name=preset]").Select(b => b.TextContent.Trim()));
        Assert.Equal("30", root.QuerySelector("#timer-minutes")!.GetAttribute("value"));
        Assert.Equal(8, KitchenTimerInput.Presets([.. Enumerable.Range(1, 12)]).Count);
    }

    [Fact]
    [Setting("mise.timers_listed")]
    public void A_done_timer_is_listed_as_long_as_was_chosen()
    {
        var now = DateTimeOffset.UnixEpoch;
        var timer = KitchenTimers.Create("Rice", 60, null, null, now);
        Assert.False(KitchenTimers.IsListed(timer, now.AddHours(2), TimeSpan.FromHours(1)));
        Assert.True(KitchenTimers.IsListed(timer, now.AddHours(2), TimeSpan.FromHours(3)));
    }

    [Fact]
    [Setting("mise.most_packs")]
    public void No_line_sent_to_Coles_has_more_than_the_most()
    {
        var rice = new ShoppingItem { Name = "rice", Product = new ShoppingProduct { Store = Store.Coles, Stockcode = "1", Name = "Rice", Packs = 40 } };
        var need = new Mise.Server.Plans.ShoppingNeed(Guid.NewGuid().ToString(), "rice", false, "", 1, default);
        var left = new Mise.Server.Plans.CoveredItem(new(rice, [need], _ => 40), [new(need, false, 0, null, Mise.Server.Plans.HomeAnswer.Ask)]);
        Assert.Equal(25, ColesTrolleyLink.Build([left], [], 25).Lines.Single().Quantity);
    }

    [Fact]
    [Setting("mise.coles_store")]
    [Setting("mise.coles_search_page")]
    [Setting("mise.coles_search_pages")]
    public async Task A_product_search_asks_the_store_chosen_in_pages_as_big_and_as_many()
    {
        var settings = new Chosen().With(MiseSettings.ColesStore, 584);
        var shop = new Answers(r => r.Method == HttpMethod.Post ? """{"data":{"accessToken":"t"}}""" : """{"data":[{"external_id":"1","meta":{"title":"Salt"}}],"pagination":{"results":900}}""");
        var search = Search(shop, settings);
        await search.SearchAsync("salt", Ct);
        Assert.Equal((1, 3), (shop.Asked.Count(a => a.EndsWith("/token", StringComparison.Ordinal)), shop.Asked.Count(a => a.Contains("storeId=0584&storeProvider=coles&limit=100&", StringComparison.Ordinal))));

        shop.Asked.Clear();
        settings.With(MiseSettings.ColesStore, 7).With(MiseSettings.SearchPage, 40).With(MiseSettings.SearchPages, 2);
        await search.SearchAsync("salt", Ct);
        // Another store, so another token.
        Assert.Equal((1, 2), (shop.Asked.Count(a => a.EndsWith("/token", StringComparison.Ordinal)), shop.Asked.Count(a => a.Contains("storeId=0007&storeProvider=coles&limit=40&", StringComparison.Ordinal))));
        // And answers kept of its own; the store every home began with has its under the words alone, as they were.
        Assert.Equal(("sea salt", "sea salt @7"), (ProductCache.Key(" Sea  salt", 584), ProductCache.Key("Sea salt", 7)));
    }

    [Theory]
    [Setting("mise.coles_search_tries")]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    public async Task A_product_search_that_fails_is_tried_as_often_as_was_chosen(int tries, int asked)
    {
        var shop = new Answers(_ => null);
        await Assert.ThrowsAsync<HttpRequestException>(() => Search(shop, new Chosen().With(MiseSettings.SearchTries, tries)).SearchAsync("salt", Ct));
        Assert.Equal(asked, shop.Asked.Count);
    }

    [Fact]
    [Setting("mise.coles_search_wait")]
    public async Task A_product_search_is_waited_for_as_long_as_was_chosen()
    {
        using var client = new HttpClient(new Silent()) { Timeout = Timeout.InfiniteTimeSpan };
        var search = new ProductSearch(client, new SearchToken(), new Said<ColesOptions>(new ColesOptions { SearchPartner = "someone" }), new Chosen().With(MiseSettings.SearchWait, TimeSpan.FromMilliseconds(50)));
        await Assert.ThrowsAnyAsync<TaskCanceledException>(() => search.SearchAsync("salt", Ct));
    }

    [Fact]
    [Setting("mise.import_wait")]
    [Setting("mise.import_size")]
    public async Task A_recipes_page_is_waited_for_and_read_as_far_as_was_chosen()
    {
        async Task<string> RefusedAsync(HttpMessageHandler site, Chosen settings)
        {
            using var client = new HttpClient(site) { Timeout = Timeout.InfiniteTimeSpan };
            return (await Assert.ThrowsAsync<RecipeImportException>(() => new RecipeImporter(client, NullLogger<RecipeImporter>.Instance, settings).ImportAsync("https://pies.example/pie", Ct))).Message;
        }

        Assert.Equal("The page took too long to respond.", await RefusedAsync(new Silent(), new Chosen().With(MiseSettings.ImportWait, TimeSpan.FromMilliseconds(50))));
        var page = new string('x', 2 << 20);
        Assert.Equal("That page is too large to import.", await RefusedAsync(new Answers(_ => page), new Chosen().With(MiseSettings.ImportSize, 1 << 20)));
        Assert.Equal("No recipe found on that page.", await RefusedAsync(new Answers(_ => page), new()));
    }

    [Theory]
    [Setting("mise.eat_at")]
    [InlineData("18:30", 14, "at", "18:30")]
    [InlineData("18:30", 19, "now", "18:30")]
    [InlineData("12:15", 14, "now", "12:15")]
    [InlineData("20:00", 19, "at", "20:00")]
    public void A_meal_with_no_time_of_its_own_is_eaten_when_the_home_says(string eatAt, int hour, string when, string serve)
    {
        var ways = CookWays.For(new Chosen().With(MiseSettings.EatAt, TimeOnly.Parse(eatAt, System.Globalization.CultureInfo.InvariantCulture)), null);
        var sheet = StartCookingModel.Resolve(new StartCookingQuery(), CookSamples.Bolognese(), null, CookSamples.People(), CookSamples.At(hour, 0), CookSamples.Zone, ways: ways);
        Assert.Equal((when, serve), (sheet.When, sheet.Serve));
    }

    [Fact]
    [Setting("mise.oven_heats")]
    public void The_oven_goes_on_as_long_before_as_it_takes()
    {
        var home = HeatingUp.Of(new Chosen().With(MiseSettings.OvenHeats, 35));
        var input = new CookPlanInput(CookSamples.RibEye(), CookSamples.RibEyeProfile(), 6, 2600, Doneness.MediumRare, CookSamples.At(18, 30), null, CookSamples.At(14, 0));
        RoastStep On(HeatingUp heats) => CookPlanner.Plan(input with { Heats = heats }).Roast.Steps.Single(s => s.Kind == RoastStepKind.Preheat);

        Assert.Equal((20, 35), (On(HeatingUp.Usual).Minutes, On(home).Minutes));
        Assert.Equal(15, (On(HeatingUp.Usual).StartTime.ToDateTimeOffset() - On(home).StartTime.ToDateTimeOffset()).TotalMinutes);
        // And nothing else of the roast is any different: not how long it's in, nor what the probe should read.
        var (usual, longer) = (CookPlanner.Plan(input).Roast, CookPlanner.Plan(input with { Heats = home }).Roast);
        Assert.Equal((usual.OvenMinutes, usual.TargetCoreC), (longer.OvenMinutes, longer.TargetCoreC));
        Assert.Equal(usual.Steps.Where(s => s.Kind != RoastStepKind.Preheat), longer.Steps.Where(s => s.Kind != RoastStepKind.Preheat));
    }

    [Theory]
    [Setting("mise.air_fryer_heats")]
    [InlineData(3, "Chips · 3 min to heat")]
    [InlineData(8, "Chips · 8 min to heat")]
    [InlineData(0, "Chips")]
    public void The_air_fryer_goes_on_as_long_before_as_it_takes(int minutes, string says)
    {
        var chips = new Recipe { Id = "chips", Title = "Chips", Servings = 4 };
        chips.Method.Add(new RecipeStep { Text = "Air fry.", Appliance = Appliance.AirFryer, Celsius = 200, Timing = new StepTiming { Kind = StepTimingKind.Fixed, Minutes = 12 } });
        var heats = HeatingUp.Of(new Chosen().With(MiseSettings.AirFryerHeats, minutes));
        var on = CookPlanner.Plan(new CookPlanInput(chips, null, 4, 0, Doneness.Unspecified, CookSamples.At(18, 30), null, CookSamples.At(14, 0)) { Heats = heats }).Heat[0];
        Assert.Equal((CookSamples.At(18, 18 - minutes), says), (on.Time.ToDateTimeOffset(), CookPlanText.HeatSub(on)));
    }

    /// <summary>What's safe is the guide's: a way of cooking it doesn't offer is never used, and its probe temperatures are nobody's to set.</summary>
    [Theory]
    [Setting("mise.doneness")]
    [InlineData("rare", Doneness.Rare, Doneness.Medium, Doneness.WellDone)]
    [InlineData("usual", Doneness.MediumRare, Doneness.Medium, Doneness.WellDone)]
    [InlineData("medium_rare", Doneness.MediumRare, Doneness.Medium, Doneness.WellDone)]
    [InlineData("medium", Doneness.Medium, Doneness.Medium, Doneness.WellDone)]
    [InlineData("medium_well", Doneness.WellDone, Doneness.WellDone, Doneness.WellDone)]
    [InlineData("well_done", Doneness.WellDone, Doneness.WellDone, Doneness.WellDone)]
    public void A_roast_is_cooked_as_its_liked_or_the_next_its_guide_has_thats_more_done(string liked, Doneness beef, Doneness pork, Doneness chicken)
    {
        var wanted = CookWays.For(new Chosen().With(MiseSettings.Doneness, liked), null).Liked;
        static RoastProfile Guide(params Doneness[] offered)
        {
            var guide = new RoastProfile();
            guide.Timings.AddRange(offered.Select(d => new RoastTiming { Doneness = d, MinutesPerKg = 40, TargetCoreC = 75 }));
            return guide;
        }

        Assert.Equal(beef, RoastCalculator.DonenessOr(CookSamples.RibEyeProfile(), Doneness.Unspecified, wanted));
        Assert.Equal(pork, RoastCalculator.DonenessOr(Guide(Doneness.Medium, Doneness.WellDone), Doneness.Unspecified, wanted));
        Assert.Equal(chicken, RoastCalculator.DonenessOr(Guide(Doneness.WellDone), Doneness.Unspecified, wanted));
        // Nothing more done to be had: the most it has.
        Assert.Equal(wanted == Doneness.Rare ? Doneness.Rare : Doneness.Medium, RoastCalculator.DonenessOr(Guide(Doneness.Rare, Doneness.Medium), wanted));
        // Medium rare that somebody chose is never cooked less. Nobody having chosen, it's as it always was: the guide's first.
        Assert.Equal(liked is "usual" or "rare" ? Doneness.Rare : Doneness.WellDone, RoastCalculator.DonenessOr(Guide(Doneness.Rare, Doneness.WellDone), wanted));
        // What was said for this roast still wins.
        Assert.Equal(Doneness.Medium, RoastCalculator.DonenessOr(CookSamples.RibEyeProfile(), Doneness.Medium, wanted));
        Assert.Equal((2000, Doneness.Medium), MealRoasts.Stored(2000, (short)Doneness.Medium, CookSamples.RibEyeProfile(), wanted));
        Assert.Equal((2000, beef), MealRoasts.Stored(2000, null, CookSamples.RibEyeProfile(), wanted));
    }

    [Fact]
    [Setting("mise.new_meal_slot")]
    public void An_assistant_that_doesnt_say_which_meal_plans_the_one_new_meals_start_as()
    {
        var lunch = new Chosen().With(MiseSettings.NewMealSlot, "lunch");
        Assert.Equal((MealSlot.Lunch, MealSlot.Supper, MealSlot.Dinner), (((Meal?)null).Slot(lunch, null), ((Meal?)Meal.Supper).Slot(lunch, null), ((Meal?)null).Slot(new Chosen(), null)));
    }

    /// <summary>A weight sent with no doneness (an assistant, or another app) isn't cooked to the guide's first, which is its least.</summary>
    [Fact]
    [Setting("mise.doneness")]
    public void A_weight_alone_is_cooked_as_roasts_are_liked()
    {
        var (recipe, guide) = (CookSamples.RibEye(), CookSamples.RibEyeProfile());
        (int, Doneness) Cooked(int grams, Doneness said, MealEntryEntity? meal = null) => CookPlanSource.RoastOr(grams, said, meal, recipe, guide, Doneness.MediumRare);
        Assert.Equal((2000, Doneness.MediumRare), Cooked(2000, Doneness.Unspecified));
        Assert.Equal((2000, Doneness.Rare), Cooked(2000, Doneness.Rare));
        var meal = new MealEntryEntity { Title = "Roast", WeightGrams = 2900, Doneness = (short)Doneness.WellDone };
        Assert.Equal((2900, Doneness.WellDone), Cooked(0, Doneness.Unspecified, meal));
        Assert.Equal((2000, Doneness.WellDone), Cooked(2000, Doneness.Unspecified, meal));
    }

    /// <summary>One cook's meal is as they like it; nobody's, or several people's, as the home does.</summary>
    [Fact]
    [Setting("mise.doneness")]
    public void A_planned_roast_is_as_its_cook_likes_it_whoever_is_looking()
    {
        var mine = new CookWays { Liked = Doneness.Rare };
        Doneness Opens(Doneness meals) => StartCookingModel.Resolve(new StartCookingQuery { Entry = "e" }, CookSamples.RibEye(), CookSamples.RibEyeProfile(), CookSamples.People(), CookSamples.At(14, 0), CookSamples.Zone,
            new MealEntry { Id = "e", RecipeId = CookSamples.RibEye().Id, Kind = MealKind.Recipe, Status = MealEntryStatus.Planned, LikedDoneness = meals }, mine).Doneness;
        Assert.Equal((Doneness.WellDone, Doneness.MediumRare), (Opens(Doneness.WellDone), Opens(Doneness.Unspecified)));
    }

    [Fact]
    [Setting("mise.doneness")]
    public void The_start_sheet_opens_on_how_somebody_likes_theirs()
    {
        var ways = CookWays.For(new Chosen().With(MiseSettings.Doneness, "well_done"), null);
        Doneness Of(StartCookingQuery q) => StartCookingModel.Resolve(q, CookSamples.RibEye(), CookSamples.RibEyeProfile(), CookSamples.People(), CookSamples.At(14, 0), CookSamples.Zone, ways: ways).Doneness;
        Assert.Equal((Doneness.WellDone, Doneness.Rare), (Of(new()), Of(new() { Doneness = "Rare" })));
        Assert.Equal(Doneness.WellDone, Assert.Single(StartCookingModel.ResolveWith(new(), [(CookSamples.RibEye(), CookSamples.RibEyeProfile())], ways.Liked)).Doneness);
    }

    [Fact]
    [Setting("mise.alarm_every")]
    [Setting("mise.alarm_for")]
    [Setting("mise.chime_loud")]
    public async Task Timers_sound_as_was_chosen_and_never_not_at_all()
    {
        async Task<string> SaysAsync(Chosen settings)
        {
            var said = (await UiRenderer.RenderAsync<CookSounds>(new Dictionary<string, object?>(), s => s.AddSettings(settings))).QuerySelector("[data-cook-sounds]")!;
            return $"{said.GetAttribute("data-every")} {said.GetAttribute("data-for")} {said.GetAttribute("data-loud")}";
        }

        Assert.Equal("10 120 usual", await SaysAsync(new()));
        Assert.Equal("30 60 quiet", await SaysAsync(new Chosen().With(MiseSettings.AlarmEvery, TimeSpan.FromSeconds(30)).With(MiseSettings.AlarmFor, TimeSpan.FromMinutes(1)).With(MiseSettings.ChimeLoud, "quiet")));
        // A screen remembers its own.
        Assert.Equal("loud", CookWays.For(Asking.With(new Chosen(), "mise-chime", "loud")).Loud);
        Assert.Equal(TimeSpan.FromSeconds(45), CookWays.For(Asking.With(new Chosen(), "mise-alarm-every", "45")).AlarmEvery);
        Assert.Equal(TimeSpan.FromMinutes(5), CookWays.For(Asking.With(new Chosen(), "mise-alarm-for", "300")).AlarmFor);
        // The first ring is when it's done, so any length has one.
        Assert.True(MiseSettings.AlarmFor.Least > 0);
        Assert.Equal(["quiet", "usual", "loud"], MiseSettings.ChimeLoud.Choices!.Select(c => c.Value));
    }

    [Fact]
    [Setting("mise.cook_tab_turns")]
    public void The_cook_tab_shows_each_piece_of_equipment_in_turn_or_always_the_flame()
    {
        var turning = new MiseModule().Info.Tabs.Single(t => t.Path == "/mise/cook").Turning!;
        var start = new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero);
        string? At(double minutes, string every = "15") => turning.Shape(new Chosen().With(MiseSettings.CookTabTurns, every), Whom.Home, start.AddMinutes(minutes));
        Assert.Equal(1 + EquipmentText.All.Count, Enumerable.Range(0, turning.Shapes.Count).Select(i => At(i * 15)).Distinct().Count());
        Assert.Equal(At(0), At(14.9));
        Assert.NotEqual(At(0), At(15));
        Assert.Equal(At(0), At(turning.Shapes.Count * 15));
        Assert.Equal(At(0, "60"), At(59, "60"));
        Assert.NotEqual(At(0, "60"), At(60, "60"));
        Assert.Null(At(0, "0"));
    }

    [Fact]
    [Setting("mise.screen_on")]
    public async Task The_screen_stays_on_as_was_chosen_and_each_screen_has_its_own()
    {
        async Task<string?> SaysAsync(Chosen settings) =>
            (await UiRenderer.RenderAsync<CookSounds>(new Dictionary<string, object?>(), s => s.AddSettings(settings))).QuerySelector("[data-screen-stays]")!.GetAttribute("data-screen-stays");

        Assert.Equal("true", await SaysAsync(new()));
        Assert.Equal("false", await SaysAsync(new Chosen().With(MiseSettings.ScreenOn, false)));
        Assert.False(CookWays.For(Asking.With(new Chosen(), "mise-screen-on", "false")).ScreenOn);
        Assert.True(CookWays.For(Asking.With(new Chosen().With(MiseSettings.ScreenOn, false), "mise-screen-on", "true")).ScreenOn);
    }

    [Fact]
    public void What_the_scripts_are_told_is_what_was_chosen()
    {
        var ways = CookWays.For(new Chosen().With(MiseSettings.EatAt, new(17, 45)).With(MiseSettings.OvenHeats, 12).With(MiseSettings.AirFryerHeats, 0).With(MiseSettings.Doneness, "medium_well").With(MiseSettings.FinishAsks, 45), null);
        Assert.Equal("""{"clock":12,"eatAt":"17:45","earlyStepsAt":"18:00","ovenHeats":12,"airFryerHeats":0,"inches":false,"liked":"DONENESS_MEDIUM_WELL","alarmEvery":10,"alarmFor":120,"loud":"usual","screenOn":true,"finishAsks":45,"timerMore":5,"askNextTime":true}""", ways.ToJson().ToJsonString());
    }

    [Fact]
    [Setting("mise.notices_look")]
    public async Task Notifications_are_looked_for_as_often_as_was_chosen()
    {
        async Task<IReadOnlyList<TimeSpan>> PeriodsAsync(Chosen settings)
        {
            var clock = new Timers();
            using var worker = new NotificationWorker(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), clock, settings, NullLogger<NotificationWorker>.Instance);
            await worker.StartAsync(Ct);
            await worker.StopAsync(Ct);
            return clock.Periods;
        }

        Assert.Equal([TimeSpan.FromSeconds(30)], await PeriodsAsync(new()));
        Assert.Equal([TimeSpan.FromSeconds(90)], await PeriodsAsync(new Chosen().With(MiseSettings.NoticesLook, TimeSpan.FromSeconds(90))));
    }

    private sealed class Timers : TimeProvider
    {
        public List<TimeSpan> Periods { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Periods.Add(period);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    private static ProductSearch Search(HttpMessageHandler shop, Chosen settings) =>
        new(new HttpClient(shop), new SearchToken(), new Said<ColesOptions>(new ColesOptions { Enabled = true, SearchPartner = "someone" }), settings);

    /// <summary>Says what it's told to; nothing is its own error.</summary>
    private sealed class Answers(Func<HttpRequestMessage, string?> says) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(says(request) is { } text ? new HttpResponseMessage { Content = new StringContent(text, Encoding.UTF8, "application/json") } : new(HttpStatusCode.InternalServerError));
        }
    }

    private sealed class Silent : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new();
        }
    }
}
