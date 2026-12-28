using System.Net;
using System.Text;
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
using Mise.Server.Plans;
using Mise.Server.Products;
using Mise.Server.Recipes;
using Mise.Server.Web;
using Mise.Server.Web.Components.Cooking.Timers;
using Mise.Server.Web.Components.Plan;
using Mise.Server.Web.Components.Recipes;
using Mise.UnitTests.Ui;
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
    [InlineData("mise.leftovers_latest", "6")]
    [InlineData("mise.freezer_stale", "3")]
    [InlineData("mise.freezer_only_portions", "8")]
    [InlineData("mise.serves_when_unknown", "4")]
    [InlineData("mise.new_recipe_serves", "4")]
    [InlineData("mise.child_portion", "0.75")]
    [InlineData("mise.new_guide_oven", "180")]
    [InlineData("mise.measures", "20")]
    [InlineData("mise.shopping_view", "all")]
    [InlineData("mise.products_first", "25")]
    [InlineData("mise.coles_store", "584")]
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
    public void Until_its_set_Mise_does_as_it_always_has(string id, string usual) => Assert.Equal(usual, MiseSettings.All.Single(s => s.Id == id).Usual);

    [Fact]
    public void Every_one_says_what_it_was_before() =>
        Assert.Equal(MiseSettings.All.Count, typeof(MiseSettingsTests).GetMethod(nameof(Until_its_set_Mise_does_as_it_always_has))!.GetCustomAttributes(typeof(InlineDataAttribute), false).Length);

    /// <summary>Food safety is nobody's to set: leftovers can only be made shorter, and the flag to freeze some stays at three days.</summary>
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
        Assert.Single(AddMealChoices.Leftovers(Thursday, [roast], 4).Usable);
        Assert.Empty(AddMealChoices.Leftovers(Thursday, [roast], 3).Usable);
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
        Assert.Contains(PlanRanges.WeeksOf(PlanRange.Rolling, Thursday, ways), w => w == Weeks.StartOf(DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture)));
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
        Assert.Equal(25, ColesTrolleyLink.Build([rice], [], 25).Lines.Single().Quantity);
    }

    [Fact]
    [Setting("mise.coles_store")]
    [Setting("mise.coles_search_page")]
    [Setting("mise.coles_search_pages")]
    public async Task A_product_search_asks_the_store_chosen_in_pages_as_big_and_as_many()
    {
        var settings = new Chosen();
        var shop = new Answers(r => r.Method == HttpMethod.Post ? """{"data":{"accessToken":"t"}}""" : """{"data":[{"external_id":"1","meta":{"title":"Salt"}}],"pagination":{"results":900}}""");
        var search = Search(shop, settings);
        await search.SearchAsync("salt", Ct);
        Assert.Equal((1, 3), (shop.Asked.Count(a => a.EndsWith("/token", StringComparison.Ordinal)), shop.Asked.Count(a => a.Contains("storeId=0584&storeProvider=coles&limit=100&", StringComparison.Ordinal))));

        shop.Asked.Clear();
        settings.With(MiseSettings.ColesStore, 7).With(MiseSettings.SearchPage, 40).With(MiseSettings.SearchPages, 2);
        await search.SearchAsync("salt", Ct);
        // Another store, so another token.
        Assert.Equal((1, 2), (shop.Asked.Count(a => a.EndsWith("/token", StringComparison.Ordinal)), shop.Asked.Count(a => a.Contains("storeId=0007&storeProvider=coles&limit=40&", StringComparison.Ordinal))));
        // And answers kept of its own; the usual store's are under the words alone, as they were.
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
        var search = new ProductSearch(client, new SearchToken(), Options.Create(new ColesOptions { SearchPartner = "someone" }), new Chosen().With(MiseSettings.SearchWait, TimeSpan.FromMilliseconds(50)));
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

    private static ProductSearch Search(HttpMessageHandler shop, Chosen settings) =>
        new(new HttpClient(shop), new SearchToken(), Options.Create(new ColesOptions { Enabled = true, SearchPartner = "someone" }), settings);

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
