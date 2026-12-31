using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Mise.IntegrationTests;

/// <summary>Cooking a recipe once for two nights (ADR-0013). Every meal has typed servings: who's eating is shared by every test in the household.</summary>
[Collection(MiseCollection.Second)]
public class CookOnceApiTests(MiseFixture fixture)
{
    private const string Planned = "/mise/v1/meal-entries", Once = "/mise/v1/cook-once", Cooks = "/mise/v1/cook-sessions";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static int week;

    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    // Two weeks of its own for each test, from a Saturday.
    private static DateOnly FreshSaturday() => new DateOnly(2083, 1, 2).AddDays(14 * Interlocked.Increment(ref week));

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task RefusedAsync(HttpResponseMessage response, string says)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.False(response.IsSuccessStatusCode, text);
        Assert.Contains(says, text);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient who, string url, object body) => who.PostAsJsonAsync(url, body, Ct);

    private static async Task<JsonNode> MadeAsync(HttpClient who, string url, object body) => await ReadAsync(await PostAsync(who, url, body));

    private static string Str(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";

    private static int Int(JsonNode? node, string name) => node?[name]?.GetValue<int>() ?? 0;

    private static bool Is(JsonNode? node, string name) => node?[name]?.GetValue<bool>() ?? false;

    private static List<JsonNode> List(JsonNode? node, string name) => [.. (node?[name]?.AsArray() ?? []).Select(n => n!)];

    /// <summary>A recipe for 4 that takes 400 g of one thing nobody else buys: 100 g a serving.</summary>
    private async Task<string> RecipeAsync(HttpClient who, string name) =>
        Str(await MadeAsync(who, "/mise/v1/recipes", new { title = $"{name} {tag}", servings = 4, ingredients = new[] { new { name = $"{name.ToLowerInvariant()}{tag}", quantity = 400.0, unit = "g" } }, steps = new[] { "Chop.", "Serve." } }), "id");

    private static async Task<string> DinnerAsync(HttpClient who, DateOnly date, string recipeId, int servings = 4) =>
        Str(await MadeAsync(who, Planned, new { date = D(date), slot = "MEAL_SLOT_DINNER", recipeId, servings }), "id");

    private static async Task<(List<JsonNode> Offers, List<JsonNode> Accepted)> OnceAsync(HttpClient who, DateOnly from)
    {
        var read = await ReadAsync(await who.GetAsync($"{Once}?startDate={D(from)}&endDate={D(from.AddDays(13))}", Ct));
        return (List(read, "offers"), List(read, "accepted"));
    }

    private static object Yes(JsonNode offer) => new { firstEntryId = Str(offer["first"], "entryId"), laterEntryId = Str(offer["later"], "entryId"), etag = Str(offer, "etag") };

    private static async Task<JsonNode> EntryAsync(HttpClient who, DateOnly day, string id) =>
        List(await ReadAsync(await who.GetAsync($"/mise/v1/weeks/{D(day)}", Ct)), "entries").Single(e => Str(e, "id") == id);

    private static async Task<double> GramsAsync(HttpClient who, DateOnly inWeek, string key)
    {
        var item = List(await ReadAsync(await who.GetAsync($"/mise/v1/weeks/{D(inWeek)}/shopping-list", Ct)), "items").Find(i => Str(i, "key") == key);
        if (item is null) return 0;
        var amount = Assert.Single(List(item, "amounts"));
        return amount["quantity"]!.GetValue<double>() * (Str(amount, "unit") == "kg" ? 1000 : 1);
    }

    [Fact]
    public async Task Accepted_the_later_is_leftovers_and_undone_its_as_it_was_with_the_right_amount_bought_each_time()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (monday, curry) = (FreshSaturday().AddDays(2), await RecipeAsync(parent, "Curry"));
        var (first, later) = (await DinnerAsync(parent, monday, curry), await DinnerAsync(parent, monday.AddDays(2), curry, 3));
        Assert.Equal(700, await GramsAsync(parent, monday, $"curry{tag}"));

        var offer = Assert.Single((await OnceAsync(parent, monday)).Offers);
        Assert.Equal((first, later, 4, 3, false), (Str(offer["first"], "entryId"), Str(offer["later"], "entryId"), Int(offer["first"], "servings"), Int(offer["later"], "servings"), Is(offer, "freeze")));
        await ReadAsync(await PostAsync(parent, Once + ":accept", Yes(offer)));

        var entry = await EntryAsync(parent, monday, later);
        Assert.Equal(("MEAL_KIND_LEFTOVERS", first, 3), (Str(entry, "kind"), Str(entry, "leftoversOfEntryId"), Int(entry, "servings")));
        Assert.Equal(700, await GramsAsync(parent, monday, $"curry{tag}"));
        var (offers, accepted) = await OnceAsync(parent, monday);
        Assert.Empty(offers);
        Assert.Equal(later, Str(Assert.Single(accepted)["later"], "entryId"));

        await ReadAsync(await PostAsync(parent, Once + ":undo", new { laterEntryId = later }));
        entry = await EntryAsync(parent, monday, later);
        Assert.Equal(("MEAL_KIND_RECIPE", curry, $"Curry {tag}", 3), (Str(entry, "kind"), Str(entry, "recipeId"), Str(entry, "recipeTitle"), Int(entry, "servings")));
        Assert.Equal(700, await GramsAsync(parent, monday, $"curry{tag}"));
        (offers, accepted) = await OnceAsync(parent, monday);
        Assert.Single(offers);
        Assert.Empty(accepted);
        await RefusedAsync(await PostAsync(parent, Once + ":undo", new { laterEntryId = later }), "nothing to put back");
    }

    [Fact]
    public async Task What_the_later_had_picked_comes_back()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var monday = FreshSaturday().AddDays(2);
        var stew = Str(await MadeAsync(parent, "/mise/v1/recipes", new
        {
            title = $"Stew {tag}", servings = 4, steps = new[] { "Stew." },
            ingredients = new object[] { new { name = "peas", pickGroup = "Vegetables", pickedByDefault = true }, new { name = "corn", pickGroup = "Vegetables" } },
        }), "id");
        async Task<string> PickedAsync(DateOnly day, params string[] names) =>
            Str(await MadeAsync(parent, Planned, new { date = D(day), slot = "MEAL_SLOT_DINNER", recipeId = stew, servings = 4, picks = new { names } }), "id");

        await PickedAsync(monday, "corn");
        var peas = await PickedAsync(monday.AddDays(1), "peas");
        // One pot can't have both.
        Assert.Empty((await OnceAsync(parent, monday)).Offers);
        await ReadAsync(await PostAsync(parent, $"{Planned}/{peas}:picks", new { picks = new { names = new[] { "corn" } } }));
        await ReadAsync(await PostAsync(parent, Once + ":accept", Yes(Assert.Single((await OnceAsync(parent, monday)).Offers))));
        await ReadAsync(await PostAsync(parent, Once + ":undo", new { laterEntryId = peas }));
        Assert.Equal(["corn"], List((await EntryAsync(parent, monday, peas))["picks"], "names").Select(n => n.GetValue<string>()));
    }

    [Fact]
    public async Task Its_refused_once_either_meal_has_changed_and_to_whoever_doesnt_plan()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var (monday, curry) = (FreshSaturday().AddDays(2), await RecipeAsync(parent, "Curry"));
        var first = await DinnerAsync(parent, monday, curry);
        var later = await DinnerAsync(parent, monday.AddDays(1), curry);
        var offer = Assert.Single((await OnceAsync(child, monday)).Offers);

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(child, Once + ":accept", Yes(offer))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(child, Once + ":decline", Yes(offer))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(child, Once + ":undo", new { laterEntryId = later })).StatusCode);

        await ReadAsync(await PostAsync(parent, $"{Planned}/{first}:extraToFreeze", new { extraToFreeze = 2 }));
        await RefusedAsync(await PostAsync(parent, Once + ":accept", Yes(offer)), "The plan has changed");
        Assert.Equal("MEAL_KIND_RECIPE", Str(await EntryAsync(parent, monday, later), "kind"));

        // Two at once: one does it.
        var again = Yes(Assert.Single((await OnceAsync(parent, monday)).Offers));
        var both = await Task.WhenAll(PostAsync(parent, Once + ":accept", again), PostAsync(parent, Once + ":accept", again));
        Assert.Single(both, r => r.IsSuccessStatusCode);
    }

    [Fact]
    public async Task A_declined_pair_isnt_offered_again_and_the_plan_is_as_it_was()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (monday, curry) = (FreshSaturday().AddDays(2), await RecipeAsync(parent, "Curry"));
        await DinnerAsync(parent, monday, curry);
        var later = await DinnerAsync(parent, monday.AddDays(1), curry);
        var offer = Assert.Single((await OnceAsync(parent, monday)).Offers);
        await ReadAsync(await PostAsync(parent, Once + ":decline", new { firstEntryId = Str(offer["first"], "entryId"), laterEntryId = later }));
        await ReadAsync(await PostAsync(parent, Once + ":decline", new { firstEntryId = Str(offer["first"], "entryId"), laterEntryId = later }));
        Assert.Empty((await OnceAsync(parent, monday)).Offers);
        Assert.Equal("MEAL_KIND_RECIPE", Str(await EntryAsync(parent, monday, later), "kind"));
        // Another night of it still is.
        await DinnerAsync(parent, monday.AddDays(3), curry);
        Assert.Single((await OnceAsync(parent, monday)).Offers);
    }

    [Fact]
    public async Task Past_the_fridge_its_frozen_when_the_first_is_cooked_and_eaten_from_the_freezer()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (monday, curry) = (FreshSaturday().AddDays(2), await RecipeAsync(parent, "Curry"));
        var first = await DinnerAsync(parent, monday, curry);
        await ReadAsync(await PostAsync(parent, $"{Planned}/{first}:extraToFreeze", new { extraToFreeze = 2 }));
        var friday = await DinnerAsync(parent, monday.AddDays(4), curry, 3);
        var offer = Assert.Single((await OnceAsync(parent, monday)).Offers);
        Assert.True(Is(offer, "freeze"));
        await ReadAsync(await PostAsync(parent, Once + ":accept", Yes(offer)));
        Assert.True(Is(await EntryAsync(parent, monday, friday), "leftoversPastFridge"));
        Assert.True(Is(Assert.Single(List(await EntryAsync(parent, monday, first), "leftovers")), "pastFridge"));
        Assert.Equal(900, await GramsAsync(parent, monday, $"curry{tag}"));

        await ReadAsync(await PostAsync(parent, $"{Planned}/{first}:cook", new { }));

        var eaten = await EntryAsync(parent, monday, friday);
        Assert.Equal(("MEAL_KIND_FREEZER", 3, D(monday), ""), (Str(eaten, "kind"), Int(eaten, "servings"), Str(eaten, "frozenOn"), Str(eaten, "leftoversOfEntryId")));
        var batch = List(await ReadAsync(await parent.GetAsync("/mise/v1/freezer-batches?includeEmpty=true", Ct)), "batches").Single(b => Str(b, "id") == Str(eaten, "freezerBatchId"));
        Assert.Equal(($"Curry {tag}", 2, curry), (Str(batch, "name"), Int(batch, "portions"), Str(batch, "recipeId")));
        // Nothing more is bought, nor less.
        Assert.Equal(900, await GramsAsync(parent, monday, $"curry{tag}"));
        Assert.Empty((await OnceAsync(parent, monday)).Accepted);
        await RefusedAsync(await PostAsync(parent, Once + ":undo", new { laterEntryId = friday }), "can't be put back");

        // Taken off the plan, its portions are there to eat.
        (await parent.DeleteAsync($"{Planned}/{friday}", Ct)).EnsureSuccessStatusCode();
        batch = List(await ReadAsync(await parent.GetAsync("/mise/v1/freezer-batches", Ct)), "batches").Single(b => Str(b, "id") == Str(batch, "id"));
        Assert.Equal(5, Int(batch, "portions"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cook_makes_enough_for_both_and_says_what_to_freeze(bool notFrozen)
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (monday, curry) = (FreshSaturday().AddDays(2), await RecipeAsync(parent, "Curry"));
        var (first, friday) = (await DinnerAsync(parent, monday, curry), await DinnerAsync(parent, monday.AddDays(4), curry, 2));
        await ReadAsync(await PostAsync(parent, Once + ":accept", Yes(Assert.Single((await OnceAsync(parent, monday)).Offers))));

        var cook = await MadeAsync(parent, Cooks, new { mealEntryId = first });
        Assert.Equal((4, 2, 6), (Int(cook, "servings"), Int(cook, "laterServings"), Int(cook["plan"], "servings")));
        var freeze = Assert.Single(List(cook, "freezeNow"));
        Assert.Equal(($"Curry {tag}", 2, D(monday.AddDays(4)), friday), (Str(freeze, "title"), Int(freeze, "portions"), Str(freeze, "date"), Str(freeze, "mealEntryId")));
        // It's being cooked for both now.
        Assert.Empty((await OnceAsync(parent, monday)).Accepted);
        await RefusedAsync(await PostAsync(parent, Once + ":undo", new { laterEntryId = friday }), "can't be put back");

        var done = await ReadAsync(await PostAsync(parent, $"{Cooks}/{Str(cook, "id")}:finish", new { markCooked = true, laterNotFrozen = notFrozen }));
        Assert.Empty(List(done, "freezeNow"));
        Assert.Equal(notFrozen, Str(done, "frozenBatchId").Length == 0);
        Assert.Equal(notFrozen ? "MEAL_KIND_LEFTOVERS" : "MEAL_KIND_FREEZER", Str(await EntryAsync(parent, monday, friday), "kind"));
    }

    [Fact]
    public async Task The_same_side_on_two_nights_is_cooked_with_the_first()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var monday = FreshSaturday().AddDays(2);
        var (lamb, fish, rice) = (await RecipeAsync(parent, "Lamb"), await RecipeAsync(parent, "Fish"), await RecipeAsync(parent, "Rice"));
        var (one, two) = (await DinnerAsync(parent, monday, lamb), await DinnerAsync(parent, monday.AddDays(1), fish, 3));
        var first = Str(await MadeAsync(parent, Planned, new { withEntryId = one, recipeId = rice }), "id");
        var later = Str(await MadeAsync(parent, Planned, new { withEntryId = two, recipeId = rice }), "id");
        Assert.Equal(700, await GramsAsync(parent, monday, $"rice{tag}"));

        var offer = Assert.Single((await OnceAsync(parent, monday)).Offers);
        Assert.Equal((first, later, $"Lamb {tag}", $"Fish {tag}"), (Str(offer["first"], "entryId"), Str(offer["later"], "entryId"), Str(offer["first"], "withTitle"), Str(offer["later"], "withTitle")));
        await ReadAsync(await PostAsync(parent, Once + ":accept", Yes(offer)));

        var dish = await EntryAsync(parent, monday, later);
        Assert.Equal(("MEAL_KIND_LEFTOVERS", two, 3), (Str(dish, "kind"), Str(dish, "withEntryId"), Int(dish, "servings")));
        Assert.Equal(700, await GramsAsync(parent, monday, $"rice{tag}"));
        // The first night cooks lamb for 4, and rice for 7.
        var cook = await MadeAsync(parent, Cooks, new { mealEntryId = one });
        Assert.Equal([4, 7], List(cook["plan"], "dishes").Select(d => Int(d, "servings")));
        await RefusedAsync(await PostAsync(parent, Once + ":undo", new { laterEntryId = later }), "can't be put back");
        await ReadAsync(await PostAsync(parent, $"{Cooks}/{Str(cook, "id")}:finish", new { markCooked = true }));
        Assert.Equal("MEAL_KIND_LEFTOVERS", Str(await EntryAsync(parent, monday, later), "kind"));
    }

    [Fact]
    public async Task Undone_after_the_shopping_the_later_isnt_bought_again()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (friday, sunday, curry) = (saturday.AddDays(6), saturday.AddDays(8), await RecipeAsync(parent, "Curry"));
        await DinnerAsync(parent, friday, curry);
        var later = await DinnerAsync(parent, sunday, curry);
        Assert.Equal((400, 400), (await GramsAsync(parent, friday, $"curry{tag}"), await GramsAsync(parent, sunday, $"curry{tag}")));
        await ReadAsync(await PostAsync(parent, Once + ":accept", Yes(Assert.Single((await OnceAsync(parent, friday)).Offers))));
        Assert.Equal((800, 0), (await GramsAsync(parent, friday, $"curry{tag}"), await GramsAsync(parent, sunday, $"curry{tag}")));

        await ReadAsync(await PostAsync(parent, $"/mise/v1/weeks/{D(friday)}/shopping-list:shopped", new { shopped = true }));
        await ReadAsync(await PostAsync(parent, Once + ":undo", new { laterEntryId = later }));
        Assert.Equal((800, 0), (await GramsAsync(parent, friday, $"curry{tag}"), await GramsAsync(parent, sunday, $"curry{tag}")));
        // Both are on the list that's done, so it can be offered again.
        Assert.Single((await OnceAsync(parent, friday)).Offers);
    }

    [Fact]
    public async Task Not_everything_is_offered()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (monday, curry) = (FreshSaturday().AddDays(2), await RecipeAsync(parent, "Curry"));
        var first = await DinnerAsync(parent, monday, curry);
        var tuesday = D(monday.AddDays(1));
        // An option, leftovers planned already, and something simple.
        await MadeAsync(parent, Planned, new { date = tuesday, slot = "MEAL_SLOT_DINNER", recipeId = curry, servings = 4, status = "MEAL_ENTRY_STATUS_CANDIDATE" });
        await MadeAsync(parent, Planned, new { date = tuesday, slot = "MEAL_SLOT_LUNCH", leftoversOfEntryId = first, servings = 2 });
        Assert.Empty((await OnceAsync(parent, monday)).Offers);

        await DinnerAsync(parent, monday.AddDays(2), curry);
        Assert.Single((await OnceAsync(parent, monday)).Offers);
        // One being cooked is too late.
        await MadeAsync(parent, Cooks, new { mealEntryId = first });
        Assert.Empty((await OnceAsync(parent, monday)).Offers);

        await RefusedAsync(await parent.GetAsync($"{Once}?startDate={tuesday}&endDate={D(monday.AddDays(80))}", Ct), "end_date");
    }

    [Fact]
    [Setting("mise.offer_cook_once")]
    public async Task Turned_off_nothing_is_offered_and_what_was_accepted_can_be_undone()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (monday, curry) = (FreshSaturday().AddDays(2), await RecipeAsync(parent, "Curry"));
        await DinnerAsync(parent, monday, curry);
        var tuesday = await DinnerAsync(parent, monday.AddDays(1), curry);
        await ReadAsync(await PostAsync(parent, Once + ":accept", Yes(Assert.Single((await OnceAsync(parent, monday)).Offers))));
        await DinnerAsync(parent, monday.AddDays(2), curry);
        var offer = Assert.Single((await OnceAsync(parent, monday)).Offers);

        await using var server = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Mise:OfferCookOnce", "false"));
        using var off = server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        off.DefaultRequestHeaders.Authorization = new("Bearer", await fixture.TokenForAsync("parent"));
        var (offers, accepted) = await OnceAsync(off, monday);
        Assert.Empty(offers);
        Assert.Single(accepted);
        await RefusedAsync(await PostAsync(off, Once + ":accept", Yes(offer)), "turned off");
        await ReadAsync(await PostAsync(off, Once + ":undo", new { laterEntryId = tuesday }));
    }
}
